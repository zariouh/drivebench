using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;

namespace DriveBench.Receiver;

public partial class MainWindow
{
    internal enum ToastTone { Information, Success, Warning, Error }

    private static readonly TimeSpan ToastLifetime = TimeSpan.FromSeconds(4);
    private DispatcherTimer? _toastTimer;
    private string? _visibleToastKey, _connectionProblem;
    private readonly HashSet<string> _reportedBackgroundToasts = new();

    internal void ShowToast(ToastTone tone, string title, string? detail = null, string? backgroundKey = null)
    {
        if (_closing || (backgroundKey != null && !_reportedBackgroundToasts.Add(backgroundKey))) return;
        _visibleToastKey = backgroundKey;
        ToastTitle.Text = title;
        ToastDetail.Text = detail ?? "";
        SetVisible(ToastDetail, !string.IsNullOrEmpty(detail));
        var (icon, ink, surface) = tone switch
        {
            ToastTone.Success => ("CheckCircle2Icon", "GoodBrush", "AccentSurfaceBrush"),
            ToastTone.Warning => ("ToastWarningIcon", "WarningBrush", "WarningSurfaceBrush"),
            ToastTone.Error => ("ToastErrorIcon", "ErrorBrush", "DangerSurfaceBrush"),
            _ => ("InfoIcon", "TextBrush", "ControlBrush")
        };
        ToastGlyph.Content = FindResource(icon);
        ToastGlyph.SetResourceReference(Control.ForegroundProperty, ink);
        ToastBadge.SetResourceReference(Border.BackgroundProperty, surface);
        ToastOverlay.Visibility = Visibility.Visible;
        _toastTimer ??= new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = ToastLifetime
        };
        _toastTimer.Stop();
        _toastTimer.Tick -= OnToastExpired;
        _toastTimer.Tick += OnToastExpired;
        _toastTimer.Start();
        if (UIElementAutomationPeer.CreatePeerForElement(ToastTitle) is { } peer)
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void OnToastExpired(object? sender, EventArgs args) => DismissToast();
    private void OnDismissMessage(object sender, RoutedEventArgs args) => DismissToast();

    internal void DismissToast()
    {
        _toastTimer?.Stop();
        ToastOverlay.Visibility = Visibility.Collapsed;
        _visibleToastKey = null;
    }

    private void ClearBackgroundToast(string key)
    {
        _reportedBackgroundToasts.Remove(key);
        if (_visibleToastKey == key) DismissToast();
    }

    private void StopToasts()
    {
        DismissToast();
        if (_toastTimer != null) _toastTimer.Tick -= OnToastExpired;
        _toastTimer = null;
    }
}
