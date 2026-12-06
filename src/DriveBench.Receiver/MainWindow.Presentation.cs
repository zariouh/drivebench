using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
            ReceiverAppearance.Apply(Application.Current.Resources, (ReceiverTheme)ThemePicker.SelectedIndex);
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
        QrFrame.Width = QrFrame.Height = compact ? 151 : 180;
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
        BodyScroll.ScrollToTop();
        Refresh();
    }

    private void OnSettings(object sender, RoutedEventArgs args) => ShowPage(SettingsPanel);
    private void OnHelp(object sender, RoutedEventArgs args) => ShowPage(HelpPanel);
    private void OnBack(object sender, RoutedEventArgs args) => ShowPage(TrustedPanel.IsVisible ? SettingsPanel : ConnectionPanel);
    private void OnConnectionSettings(object sender, RoutedEventArgs args) => ShowPage(ConnectionPanel);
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
        ClearPairingVisual();
        ShowPage(ConnectionPanel);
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
        SetVisible(SetupPanel, false);
        SetVisible(SetupIllustration, false);
        SetVisible(SessionPanel, true);
        SetVisible(DisconnectButton, ConnectionPanel.IsVisible && view.Connected);
        SetText(Status, state.Headline);
        SetText(StatusHint, state.Detail);
        SetText(Output, state.Controller);
        SetText(Details, view.Connected
            ? $"Connected · {(UsbSelected ? "Direct USB" : "Wi-Fi / local network")}"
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
        if (ConnectionPanel.IsVisible && ControlsPreview.IsExpanded) PresentControls(readback);
    }

    private void PresentControls(OutputReadback readback)
    {
        var observed = readback is OutputReadback.Matches or OutputReadback.PersistentMismatch
            ? _output.Status.Verification.Observed : null;
        SetText(PreviewSource, observed.HasValue ? "Observed Windows controller output" : "Windows controller observation unavailable");
        SetVisible(SteeringText, observed.HasValue);
        SetVisible(SteeringPreview.Parent as UIElement ?? SteeringPreview, observed.HasValue);
        SetVisible(ThrottleText, observed.HasValue);
        SetVisible(ThrottlePreview, observed.HasValue);
        SetVisible(BrakeText, observed.HasValue);
        SetVisible(BrakePreview, observed.HasValue);
        SetVisible(ButtonsPreview, observed.HasValue);
        if (observed is not { } report) return;

        int steering = (int)Math.Round(report.LeftX * 100d / short.MaxValue);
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
