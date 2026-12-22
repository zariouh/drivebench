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
    private OutputReadback? _lastReadback;
    private bool _darkCaption;
    private FrameworkElement? _activeView;
    private bool _selectingNavigation;
    private bool _compactWarningLayout;
    private readonly string _usbDetails, _lanDetails, _pairedFooter;
    private readonly System.Windows.Threading.DispatcherTimer _previewTimer = new(
        System.Windows.Threading.DispatcherPriority.Render) { Interval = TimeSpan.FromSeconds(1d / 60) };

    private void UpdatePreviewSchedule()
    {
        bool show = !_closing && WindowState != WindowState.Minimized && ConnectionPanel.IsVisible && SessionPanel.IsVisible;
        if (show == _previewTimer.IsEnabled) return;
        if (show) { UpdatePreview(); _previewTimer.Start(); }
        else _previewTimer.Stop();
    }

    private void UpdatePreview()
    {
#if DB11
        using var measure = DriveBench.Transport.RemoteReceiver.Measure("wpf-preview");
#endif
        var sample = _host?.ReadPreviewStatus();
        var observation = sample is { RealDriver: true } complete ? complete.Verification.Observed : null;
        PresentControls(observation, sample is { RealDriver: true, State: LeaseState.Armed } ? sample : null);
    }

    private bool Confirm(string title, string description, string action, bool destructive = false) =>
        ShowReceiverDialog(new ReceiverConfirmation(this, title, description, action, destructive));

    private bool ShowReceiverDialog(ReceiverConfirmation dialog)
    {
        bool alreadyShaded = ModalShade.IsVisible;
        SetVisible(ModalShade, true);
        try { return dialog.ShowDialog() == true; }
        finally { SetVisible(ModalShade, alreadyShaded); }
    }

    private void FitWorkArea()
    {
        if (WindowState != WindowState.Normal) return;
        var monitor = ReadMonitorWorkArea(this);
        var maximum = monitor?.Size ?? SystemParameters.WorkArea.Size;
        MinWidth = Math.Min(MinWidth, maximum.Width);
        MinHeight = Math.Min(MinHeight, maximum.Height);
        if (Width > maximum.Width) Width = maximum.Width;
        if (Height > maximum.Height) Height = maximum.Height;
        if (monitor is { } targetMonitor)
            Dispatcher.InvokeAsync(() => KeepCaptionOnScreen(targetMonitor.Window, targetMonitor.Work),
                System.Windows.Threading.DispatcherPriority.Loaded);
    }

    internal static Size MonitorWorkArea(Window window) =>
        ReadMonitorWorkArea(window)?.Size ?? SystemParameters.WorkArea.Size;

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
    private void OnWindowDpiChanged(object sender, DpiChangedEventArgs args) => Dispatcher.InvokeAsync(() =>
    {
        FitWorkArea();
        PrepareMeters();
    });

    private void ApplyCaptionAppearance()
    {
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            int dark = _darkCaption ? 1 : 0;
            _ = DwmSetWindowAttribute(source.Handle, 20, ref dark, sizeof(int));
        }
    }

    private void OnThemeChanged(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded || _selectingSavedAppearance || sender is not RadioButton { Tag: string name } ||
            !Enum.TryParse<ReceiverTheme>(name, out var theme)) return;
        if (_preferences.Theme != theme)
        {
            _preferences = _preferences with { Theme = theme };
            SavePreferences();
        }
        UpdateAppearance();
    }

    private void OnSystemAppearanceChanged(object? sender, PropertyChangedEventArgs args) =>
        Dispatcher.InvokeAsync(UpdateAppearance);
    private void OnUserPreferenceChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs args) =>
        Dispatcher.InvokeAsync(UpdateAppearance);

    private void UpdateAppearance()
    {
        if (_closing) return;
        _darkCaption = ReceiverAppearance.Apply(Application.Current.Resources, _preferences.Theme);
        ApplyCaptionAppearance();
        UpdateComposition();
        PrepareMeters();
    }

    private void OnWindowStateChanged(object? sender, EventArgs args)
    {
        if (IsLoaded && WindowState != WindowState.Minimized) Refresh();
        UpdatePreviewSchedule();
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (args.WidthChanged) UpdateComposition();
    }

    private void UpdateComposition()
    {
        if (WorkspaceFrame == null) return;
        bool enlarged = (double)FindResource("BodySize") > 20;
        bool iconRail = ActualWidth < 920 || enlarged && ActualWidth < 1280;
        Caption.Compact = ActualWidth < 580 || enlarged && ActualWidth < 780;
        bool narrow = ActualWidth < 780;
        RailColumn.Width = new GridLength(iconRail ? 72 : ActualWidth < 1200 ? 208 : 240);
        Rail.SetResourceReference(System.Windows.Controls.Border.PaddingProperty, iconRail ? "CompactRailInset" : "RailInset");
        WorkspaceFrame.SetResourceReference(System.Windows.Controls.Border.PaddingProperty,
            narrow ? "NarrowWorkspaceInset" : iconRail ? "CompactWorkspaceInset" : ActualWidth < 1200 ? "ReducedWorkspaceInset" : "WorkspaceInset");
        SetVisible(ConnectionButtonLabel, !iconRail);
        SetVisible(SavedPhonesButtonLabel, !iconRail);
        SetVisible(HelpButtonLabel, !iconRail);
        SetVisible(SettingsButtonLabel, !iconRail);
        ToolTipService.SetToolTip(ConnectionButton, iconRail ? "Connection" : null);
        ToolTipService.SetToolTip(SavedPhonesButton, iconRail ? "Saved phones" : null);
        ToolTipService.SetToolTip(HelpButton, iconRail ? "Diagnostics" : null);
        ToolTipService.SetToolTip(SettingsButton, iconRail ? "Settings" : null);
        var labelInset = iconRail ? new Thickness(16, 9, 0, 9) : new Thickness(18, 9, 18, 9);
        ConnectionButton.Padding = SavedPhonesButton.Padding = HelpButton.Padding = SettingsButton.Padding = labelInset;
        if (AppearanceOptions != null) AppearanceOptions.Columns = narrow ? 1 : 3;
        bool stackedHeading = narrow || enlarged && ActualWidth < 1120;
        ArrangeHeading(ConnectionHeading, ConnectionHeadingBadge, stackedHeading);
        Reflow(TransportPicker, UsbChoice, ActualWidth < 660);
        Reflow(Pedals, BrakeInstrument, ActualWidth < 660);
        if (PairHeading != null)
        {
            ArrangeHeading(PairHeading, PairHeadingBadge, stackedHeading);
            Reflow(PairActions, CancelPairingButton, stackedHeading);
            CancelPairingButton.Margin = stackedHeading ? new Thickness(0, 14, 0, 0) : new Thickness(20, 0, 0, 0);
            Reflow(PairLayout, QrRegion, ActualWidth < 900);
            QrRegion.Padding = ActualWidth < 900 ? new Thickness(0, 24, 0, 0) : new Thickness(24, 0, 0, 0);
            QrRegion.BorderThickness = ActualWidth < 900 ? new Thickness(0, 1, 0, 0) : new Thickness(1, 0, 0, 0);
        }
        if (RecordingActions != null) Reflow(RecordingActions, RecordingButtons, ActualWidth < 960);
        Reflow(ConnectionCardGrid, SetupController, narrow);
        SetupController.BorderThickness = narrow ? new Thickness(0, 1, 0, 0) : new Thickness(1, 0, 0, 0);
        SetupController.Margin = narrow ? new Thickness(24, 18, 24, 0) : default;
    }

    private static void ArrangeHeading(Grid heading, FrameworkElement badge, bool stacked)
    {
        Reflow(heading, badge, stacked);
        badge.Margin = stacked ? new Thickness(0, 14, 0, 0) : new Thickness(20, 5, 0, 0);
        badge.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    private static void Reflow(Grid grid, FrameworkElement trailing, bool stacked)
    {
        if (Grid.GetRow(trailing) == (stacked ? 1 : 0)) return;
        int last = grid.ColumnDefinitions.Count - 1;
        Grid.SetRow(trailing, stacked ? 1 : 0);
        Grid.SetColumn(trailing, stacked ? 0 : last);
        if (grid.Children[0] is FrameworkElement leading)
            Grid.SetColumnSpan(leading, stacked ? grid.ColumnDefinitions.Count : 1);
        Grid.SetColumnSpan(trailing, stacked ? grid.ColumnDefinitions.Count : 1);
        trailing.Margin = stacked ? new Thickness(0, 16, 0, 0) : default;
    }

    private void ApplyStatusTone(StatusTone tone)
    {
        if (StatusBadge.Tag is StatusTone previous && previous == tone) return;
        ApplyBadge(StatusBadge, StatusBadgeText, tone);
        StatusBadgeIcon.Content = FindResource(tone == StatusTone.Good ? "CheckIcon" :
            tone is StatusTone.Warning or StatusTone.Error ? "AlertTriangleIcon" : "CircleIcon");
        StatusBadgeIcon.SetResourceReference(ForegroundProperty, ToneBrush(tone));
        SetupOutputIcon.Content = FindResource(tone == StatusTone.Good ? "CheckCircle2Icon" :
            tone is StatusTone.Warning or StatusTone.Error ? "AlertTriangleIcon" : "CircleIcon");
        SetupOutputIcon.SetResourceReference(ForegroundProperty, ToneBrush(tone));
    }

    private static string ToneBrush(StatusTone tone) => tone switch
    {
        StatusTone.Good => "AccentBrush",
        StatusTone.Warning or StatusTone.Error => "WarningBrush",
        _ => "MutedBrush"
    };

    private static void ApplyBadge(Border badge, TextBlock text, StatusTone tone)
    {
        if (badge.Tag is StatusTone previous && previous == tone) return;
        badge.Tag = tone;
        badge.SetResourceReference(Border.BackgroundProperty, tone switch
        {
            StatusTone.Good => "AccentSurfaceBrush",
            StatusTone.Warning or StatusTone.Error => "WarningSurfaceBrush",
            _ => "ControlBrush"
        });
        text.SetResourceReference(TextBlock.ForegroundProperty, ToneBrush(tone));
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
        EnsurePage(page);
        if (page != ConnectionPanel && page != PairPanel) _pairAfterSelection = false;
        if (!ReferenceEquals(_activeView, page))
        {
            _activeView = page;
            Workspace.ScrollToTop();
        }
        SetVisible(ConnectionPanel, page == ConnectionPanel);
        SetVisible(PairPanel, page == PairPanel);
        SetVisible(SettingsPanel, page == SettingsPanel);
        SetVisible(TrustedPanel, page == TrustedPanel);
        SetVisible(HelpPanel, page == HelpPanel);
        var selected = page == SettingsPanel ? SettingsButton : page == TrustedPanel ? SavedPhonesButton :
            page == HelpPanel ? HelpButton : ConnectionButton;
        _selectingNavigation = true;
        selected.IsChecked = true;
        _selectingNavigation = false;
        UpdateComposition();
        Refresh();
        if (page == HelpPanel) RenderHealth();
        UpdatePreviewSchedule();
    }

    private void OnNavigate(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded || _selectingNavigation || sender is not RadioButton item) return;
        if (item == ConnectionButton) OnShowConnection(sender, args);
        else if (item == SavedPhonesButton) OnTrustedDevices(sender, args);
        else if (item == HelpButton) OnHelp(sender, args);
        else if (item == SettingsButton) OnSettings(sender, args);
    }

    private void OnShowConnection(object sender, RoutedEventArgs args)
    {
        _editingConnection = false;
        if (_boundAdapter is { } adapter)
        {
            _syncingTransport = true;
            (adapter.Usb != null ? UsbChoice : LocalChoice).IsChecked = true;
            _selectedAdapter = adapter;
            _syncingTransport = false;
        }
        ShowPage(_pairingPage ? PairPanel : ConnectionPanel);
        if (_receiver == null) UpdateSetup();
    }

    private void OnSettings(object sender, RoutedEventArgs args) { _editingConnection = false; ShowPage(SettingsPanel); }
    private void OnHelp(object sender, RoutedEventArgs args) { _editingConnection = false; ShowPage(HelpPanel); }

    private async void OnConnectionSettings(object sender, RoutedEventArgs args)
    {
        _editingConnection = _receiver != null;
        ShowPage(ConnectionPanel);
        SetVisible(SetupPanel, true);
        SetVisible(SessionPanel, false);
        SetVisible(DisconnectButton, false);
        await LoadAdaptersAsync();
    }

    private void OnConnectionDetails(object sender, RoutedEventArgs args)
    {
        var adapter = _boundAdapter ?? _selectedAdapter;
        var details = new (string Label, string Value)[]
        {
            ("Connection", (adapter?.Usb != null || adapter == null && UsbSelected) ? "Direct USB" : "Wi-Fi / LAN"),
            ("Selected adapter", adapter?.Name ?? "No adapter selected"),
            ("Address", adapter?.Address.ToString() ?? "Unavailable"),
            ("Phone", PhoneSummary),
            ("Controls", InputSummary),
            ("Controller output", _controllerSummary)
        };
        var panel = new StackPanel();
        foreach (var (label, value) in details)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 13) };
            var text = new TextBlock { Text = label, Width = 155 };
            text.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            DockPanel.SetDock(text, Dock.Left);
            row.Children.Add(text);
            row.Children.Add(new TextBlock { Text = value, TextAlignment = TextAlignment.Right });
            panel.Children.Add(row);
        }
        var dialog = new ReceiverConfirmation(this, "Connection details", panel, "Copy details");
        if (ShowReceiverDialog(dialog)) OnCopyConnectionInfo(sender, args);
    }

    private bool _openingBuildDetails;

    private async void OnBuildDetails(object sender, RoutedEventArgs args)
    {
        if (_openingBuildDetails || _closing) return;
        _openingBuildDetails = true;
        try
        {
            string build = await GetBuildDetailsAsync();
            if (_closing || !HelpPanel.IsVisible) return;
            var details = new StackPanel();
            details.Children.Add(new TextBlock { Text = build, Style = (Style)FindResource("Supporting") });
            var copy = new Button { Content = "Copy build information", HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 12, 0, 0) };
            copy.Click += OnCopyBuild;
            details.Children.Add(copy);
            ShowReceiverDialog(new ReceiverConfirmation(this, "Build & runtime details", details));
        }
        finally { _openingBuildDetails = false; }
    }


    private void OnDriverHelp(object sender, RoutedEventArgs args)
    {
        if (MessageBox.Show(this, "Open the official ViGEmBus download page? After installing the driver, reopen Receiver.",
            "Set up the Xbox controller", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try { Process.Start(new ProcessStartInfo("https://github.com/nefarius/ViGEmBus/releases") { UseShellExecute = true }); }
        catch (Win32Exception) { ShowToast(ToastTone.Error, "Couldn’t open the browser", "Look for ViGEmBus releases on GitHub."); }
    }

    private void ClearPairingVisual()
    {
        _pairText = null;
        _pairingPage = false;
        if (PairQr == null) return;
        PairQr.Source = null;
        SetVisible(QrFrame, false);
        SetVisible(CopyButton, false);
    }

    private void InvalidatePairingPresentation(bool expired, bool canRenew)
    {
        _pairingPage = true;
        SetText(PairTitle, expired ? "Your pairing code expired" : "Your pairing code is no longer valid");
        SetText(QrCaption, "Generate a new code to continue.");
        SetVisible(ExpiredCode, true);
        SetVisible(RegenerateButton, true);
        RegenerateButton.IsEnabled = canRenew;
    }

    private void OnCancelPair(object sender, RoutedEventArgs args)
    {
        _receiver?.CancelPairing(_qrUntil);
        ClearPairingVisual();
        ShowPage(ConnectionPanel);
    }

    private void OnKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Escape) return;
        if (PairPanel.IsVisible) OnCancelPair(sender, args);
        else if (_editingConnection) OnShowConnection(sender, args);
        else return;
        args.Handled = true;
    }

    private void ApplyPresentation(ReceiverPresentation state, ReceiverView view, OutputReadback readback)
    {
        if (_stopping) return;
        var usb = state.UsbLost || _boundAdapter?.Usb != null;
        bool session = view.Connected || view.Authenticating;
        bool warning = readback is OutputReadback.VerificationUnavailable or OutputReadback.PersistentMismatch;
        PresentHealth(view, state);

        if (_lastReadback != readback)
        {
            _lastReadback = readback;
            RecordControllerEvent(state.Controller);
        }
        if (_editingConnection) return;
        SetVisible(SetupPanel, !session);
        SetVisible(SessionPanel, session);
        SetVisible(DisconnectButton, view.Connected);
        if (session) SetVisible(FixConnectionButton, state.UsbLost || _bindingChanged);
        SetWarningLayout(session && warning);

        if (!session)
        {
            UpdateSetup(state.UsbLost, state, readback);
            UpdatePreviewSchedule();
            return;
        }

        SetText(Status, state.Headline);
        SetText(StatusHint, state.Detail);
        SetText(StatusBadgeText, warning ? "Check controller" : view.Armed ? "Phone connected" :
            view.WaitingForNeutralProof ? "Waiting for neutral" : view.Authenticating ? "Authenticating" :
            view.Recovering || view.ControlsInterrupted ? "Input interrupted" : "Preparing controls");
        ApplyStatusTone(state.Tone);
        SetText(Output, state.Controller);
        if (Output.Tag is not StatusTone previous || previous != state.Tone)
        {
            Output.Tag = state.Tone;
            Output.SetResourceReference(TextBlock.ForegroundProperty, ToneBrush(state.Tone));
        }
        SetText(PhoneLabel, view.Connected ? view.PhoneName ?? "Controller phone" : "Connecting phone");
        SetText(Details, usb ? _usbDetails
            : _lanDetails);
        SetText(ConnectionFooter, view.Connected ? _pairedFooter
            : "Establishing trusted connection");
        SetText(SessionActionTitle, view.Armed ? "You’re connected." : "Controls activate automatically.");
        SetText(SessionActionHint, view.Armed ? (warning ? "Review the output warning before continuing." : "Minimize DriveBench and return to your game.")
            : state.Detail);
        SetVisible(OutputWarning, warning && view.Connected);
        if (warning)
        {
            SetText(WarningTitle, readback == OutputReadback.PersistentMismatch ? "Controller output differs" : "Controller verification unavailable");
            SetText(WarningDetail, state.Detail);
        }
        UpdatePreviewSchedule();
    }

    private void SetWarningLayout(bool shown)
    {
        if (shown == _compactWarningLayout) return;
        _compactWarningLayout = shown;
        ConnectionHeading.Margin = new Thickness(0, 0, 0, shown ? 16 : 20);
        ConnectedStrip.Margin = new Thickness(0, 0, 0, shown ? 12 : 16);
        PreviewCard.Padding = shown ? new Thickness(18, 14, 18, 14) : new Thickness(20, 18, 20, 16);
        PreviewCard.MinHeight = shown ? 184 : 196;
        SessionActions.Margin = new Thickness(0, shown ? 12 : 16, 0, 0);
    }

    private ReceiverView? _healthView;
    private string _controllerSummary = "Not running";
    private string PhoneSummary => _healthView?.Connected == true ? "Connected" :
        _healthView?.Authenticating == true ? "Authenticating" : "Not connected";
    private string InputSummary => _healthView?.Armed == true ? "Controls active" :
        _healthView?.WaitingForNeutralProof == true ? "Waiting for neutral" :
        _healthView?.ControlsInterrupted == true || _healthView?.Recovering == true ? "Waiting for fresh input" : "Inactive";

    private void PresentHealth(ReceiverView view, ReceiverPresentation state)
    {
        var previous = (PhoneSummary, InputSummary, _controllerSummary);
        _healthView = view;
        _controllerSummary = state.Controller;
        if (HelpPanel.IsVisible && previous != (PhoneSummary, InputSummary, _controllerSummary))
            RenderHealth();
    }

    private void SetControllerSummary(string text)
    {
        _controllerSummary = text;
        if (HelpPanel.IsVisible && HelpControllerStatus != null)
            SetText(HelpControllerStatus, text);
    }

    private void RenderHealth()
    {
        if (HealthPhoneValue == null) return;
        bool connected = _healthView?.Connected == true;
        bool armed = _healthView?.Armed == true;
        SetText(HealthPhoneValue, PhoneSummary);
        SetText(HealthPhoneDetail, connected ? "Authenticated connection to this Receiver." : "Waiting for a phone to connect.");
        ApplyBadge(HealthPhoneBadge, HealthPhoneValue, connected ? StatusTone.Good : StatusTone.Neutral);
        SetText(HealthInputValue, InputSummary);
        SetText(HealthInputDetail, armed ? "Fresh input is being accepted." :
            connected ? "Controls activate automatically when ready." : "No controls are being accepted from a phone.");
        ApplyBadge(HealthInputBadge, HealthInputValue, armed ? StatusTone.Good : StatusTone.Neutral);
        SetText(HealthOutputValue, _controllerSummary);
        var (detail, tone) = _controllerSummary switch
        {
            "Output verified" => ("Windows readback matched the submitted controller report.", StatusTone.Good),
            "Confirmed controller output mismatch" => ("Windows readback differed from the submitted report.", StatusTone.Error),
            "Controller verification unavailable" => ("A current Windows readback is unavailable.", StatusTone.Warning),
            "Controller unavailable" or "Restoring controller" => ("Controller output is currently unavailable.", StatusTone.Warning),
            _ => ("Windows controller status is shown independently of the phone connection.", StatusTone.Neutral)
        };
        SetText(HealthOutputDetail, _controllerSummary == "Controller unavailable" ? _output.Availability.Reason : detail);
        SetText(HelpControllerStatus, _controllerSummary);
        ApplyBadge(HealthOutputBadge, HealthOutputValue, tone);
    }

    private enum PreviewKind { Unknown, Unavailable, Submitted, Observed }
    private PreviewKind _previewKind;
    private PadReport? _lastPreview;

    private void PresentControls(ObservedController? observed, HostStatus? submitted = null)
    {
        bool observedOutput = observed != null;
        bool submittedOutput = submitted is { CompletedTicks: > 0 };
        // A verification change must be visible even for identical axis values.
        var kind = observedOutput ? PreviewKind.Observed :
            submittedOutput ? PreviewKind.Submitted : PreviewKind.Unavailable;
#if DB11
        bool frozen = RemoteReceiver.FrozenPreview;
#endif
        if (kind != _previewKind)
        {
            string source = observedOutput ? "Observed controller output" :
                submittedOutput ? "Last submitted report · output not verified" : "Windows controller observation unavailable";
#if DB11
            if (frozen && kind != PreviewKind.Unavailable)
                source = observedOutput ? "Observed · preview frozen" : "Unverified · preview frozen";
#endif
            SetText(PreviewSource, source);
            SetVisible(PreviewValues, observedOutput || submittedOutput);
            SetVisible(MenuBadge, observedOutput || submittedOutput);
            SetVisible(PreviewUnavailable, !observedOutput && !submittedOutput);
            _previewKind = kind;
        }
        if (kind == PreviewKind.Unavailable) return;

        var report = observed is { } readback
            ? new PadReport(readback.LeftX, readback.Brake, readback.Throttle, (readback.Buttons & 0x0010) != 0)
            : submitted!.Value.Report;
#if DB11
        // Keep the same timer, status reads, availability and verification transitions.
        // Hold just the graphics at neutral and explicitly identify the experimental view.
        if (frozen) report = default;
#endif
        var previous = _lastPreview;
        if (previous == report) return;
        if (previous?.Steering != report.Steering)
        {
            double value = Math.Clamp(report.Steering * 100d / short.MaxValue, -100, 100);
            if (SteeringPreview.Value != value) SteeringPreview.Value = value;
            ((MeterLabelPanel)SteeringText.Parent).Show(SteeringText, _steeringLabels[100 + (int)Math.Round(value)]);
        }
        if (previous?.Throttle != report.Throttle)
            UpdatePedal(ThrottlePreview, ThrottleText, report.Throttle);
        if (previous?.Brake != report.Brake)
            UpdatePedal(BrakePreview, BrakeText, report.Brake);
        if (previous?.Start != report.Start)
            SetText(MenuState,
#if DB11
                frozen ? "Menu frozen" :
#endif
                report.Start ? "Menu pressed" : "Menu released");
        _lastPreview = report;
    }
    private readonly object[] _pedalValues = new object[256];
    // Odd denominators (32767 and 255) rule out midpoint ties.
    private readonly MeterLabelPanel.Label[] _steeringLabels = new MeterLabelPanel.Label[201];
    private readonly MeterLabelPanel.Label[] _pedalLabels = new MeterLabelPanel.Label[101];

    private (double Dpi, double Size, Color? Color, string Culture)? _labelStyle;

    private void PrepareMeters()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var style = (dpi.PixelsPerDip, SteeringText.FontSize,
            (SteeringText.Foreground as SolidColorBrush)?.Color, System.Globalization.CultureInfo.CurrentCulture.Name);
        if (_labelStyle == style) return;
        _labelStyle = style;
        for (int i = 0; i < _pedalValues.Length; i++)
            _pedalValues[i] ??= i * 100d / byte.MaxValue;


        // Shape each distinct label once with the actual WPF style, including tabular
        // numerals. All three meters share the same style. No raster scaling.
        var sample = new TextBlock
        {
            Style = SteeringText.Style, FontFamily = SteeringText.FontFamily,
            FontSize = SteeringText.FontSize, Foreground = SteeringText.Foreground,
            Language = SteeringText.Language, UseLayoutRounding = UseLayoutRounding
        };
        VisualTreeHelper.SetRootDpi(sample, dpi);
        TextOptions.SetTextFormattingMode(sample, TextOptions.GetTextFormattingMode(SteeringText));
        for (int i = -100; i <= 100; i++)
        {
            _steeringLabels[100+i] = Prepare(i.ToString("+0;-0;0") + "%");
            if (i >= 0) _pedalLabels[i] = Prepare(i.ToString("0") + "%");
        }
        _lastPreview = null;
        if (_previewTimer.IsEnabled && WindowState != WindowState.Minimized) UpdatePreview();

        MeterLabelPanel.Label Prepare(string text)
        {
            sample.Text = text;
            sample.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            sample.Arrange(new Rect(sample.DesiredSize));
            var drawing = VisualTreeHelper.GetDrawing(sample);
            if (drawing == null || drawing.Bounds.IsEmpty || !drawing.CanFreeze)
                return new(text, sample.DesiredSize, null); // leave rendering to the original TextBlock
            drawing.Freeze();
            return new(text, sample.DesiredSize, drawing);
        }
    }

    private void UpdatePedal(ReceiverMeter meter, TextBlock label, byte raw)
    {
        double value = raw * 100d / byte.MaxValue;
        if (meter.Value != value)
            meter.SetValue(ReceiverMeter.ValueProperty, _pedalValues[raw] ?? value);
        ((MeterLabelPanel)label.Parent).Show(label, _pedalLabels[(int)Math.Round(value)]);
    }
}
