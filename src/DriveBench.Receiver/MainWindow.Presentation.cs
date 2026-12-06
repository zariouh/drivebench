using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DriveBench.Core;
using DriveBench.Transport;

namespace DriveBench.Receiver;

public partial class MainWindow
{
    private StatusTone? _tone;

    private void FitWorkArea()
    {
        if (PresentationSource.FromVisual(this)?.CompositionTarget is { } target)
        {
            var area = SystemParameters.WorkArea;
            Width = Math.Min(Width, area.Width - 12);
            Height = Math.Min(Height, area.Height - 12);
        }
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (ThemePicker.SelectedIndex >= 0)
        {
            var theme = (ReceiverTheme)ThemePicker.SelectedIndex;
            ReceiverAppearance.Apply(Application.Current.Resources, theme);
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
            ReceiverAppearance.Apply(Application.Current.Resources, (ReceiverTheme)ThemePicker.SelectedIndex);
    }

    private void OnWindowStateChanged(object? sender, EventArgs args)
    {
        if (IsLoaded && WindowState != WindowState.Minimized) Refresh();
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (Body == null) return;
        bool compact = ActualWidth < 530;
        Body.Margin = compact ? new Thickness(14, 13, 14, 10) : new Thickness(23, 18, 23, 14);
        SetVisible(SetupIllustration, !compact && _receiver == null);
        QrFrame.Width = QrFrame.Height = compact ? 138 : 180;
    }

    private static void SetText(TextBlock element, string text)
    {
        if (element.Text != text) element.Text = text;
    }

    private static void SetVisible(UIElement element, bool visible)
    {
        var value = visible ? Visibility.Visible : Visibility.Collapsed;
        if (element.Visibility != value) element.Visibility = value;
    }

    private void ShowPage(FrameworkElement page)
    {
        foreach (var panel in new[] { ConnectionPanel, PairPanel, SettingsPanel, TrustedPanel, HelpPanel })
            SetVisible(panel, ReferenceEquals(panel, page));
        bool home = ReferenceEquals(page, ConnectionPanel);
        SetVisible(BackButton, !home && page != PairPanel);
        SetVisible(SettingsButton, home);
        SetVisible(HelpButton, home);
        SetVisible(DisconnectButton, home && _receiver?.View.Connected == true);
        BodyScroll.ScrollToTop();
        Refresh();
    }

    private void OnSettings(object sender, RoutedEventArgs args) { _editingConnection = false; ShowPage(SettingsPanel); }
    private void OnHelp(object sender, RoutedEventArgs args) => ShowPage(HelpPanel);
    private void OnBack(object sender, RoutedEventArgs args) => ShowPage(TrustedPanel.IsVisible ? SettingsPanel : ConnectionPanel);
    private async void OnConnectionSettings(object sender, RoutedEventArgs args)
    {
        _editingConnection = true;
        ShowPage(ConnectionPanel);
        SetVisible(SetupPanel, true);
        SetVisible(SessionPanel, false);
        SetVisible(DisconnectButton, false);
        await LoadAdaptersAsync();
    }
    private void OnPreviewChanged(object sender, RoutedEventArgs args) => Refresh();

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
        if (_receiver?.View.Connected != true) SetText(StatusHint, "Pairing cancelled. You can generate another code when ready.");
    }

    private void OnKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Escape || ConnectionPanel.IsVisible) return;
        if (PairPanel.IsVisible) OnCancelPair(sender, args);
        else OnBack(sender, args);
        args.Handled = true;
    }

    private void ApplyPresentation(ReceiverPresentation state, ReceiverView view, OutputReadback readback)
    {
        if (_editingConnection || _stopping) return;
        SetVisible(SetupPanel, false);
        SetVisible(SetupIllustration, false);
        SetVisible(SessionPanel, true);
        SetVisible(DisconnectButton, ConnectionPanel.IsVisible && view.Connected);
        SetText(Status, state.Headline);
        SetText(StatusHint, state.Detail);
        SetText(Output, state.Controller);
        SetText(Details, view.Authenticating ? "Completing authenticated connection" : view.Connected
            ? $"{view.PhoneName ?? "Controller phone"} · Connected · {(_boundAdapter?.Usb != null ? "Direct USB" : "Wi-Fi / local network")}"
            : "Phone disconnected");
        if (_tone != state.Tone)
        {
            _tone = state.Tone;
            Status.SetResourceReference(TextBlock.ForegroundProperty, state.Tone switch
            {
                StatusTone.Good => "GoodBrush", StatusTone.Warning => "WarningBrush",
                StatusTone.Error => "ErrorBrush", _ => "TextBrush"
            });
        }
        if (ConnectionPanel.IsVisible && ControlsPreview.IsExpanded) PresentControls(_host?.CurrentObservation);
    }

    private void PresentControls(ObservedController? observed)
    {
        SetText(PreviewSource, observed.HasValue ? "Observed Windows controller output" : "Windows controller observation unavailable");
        SetVisible(SteeringText, observed.HasValue);
        SetVisible(SteeringPreview.Parent as UIElement ?? SteeringPreview, observed.HasValue);
        SetVisible(ThrottleText, observed.HasValue);
        SetVisible(ThrottlePreview, observed.HasValue);
        SetVisible(BrakeText, observed.HasValue);
        SetVisible(BrakePreview, observed.HasValue);
        SetVisible(ButtonsPreview, observed.HasValue);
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
        SetText(ButtonsPreview, (report.Buttons & 0x10) == 0 ? "Start / Menu · Released" : "Start / Menu · Pressed");
    }
}
