using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Animation;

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
        if (ToastOverlay.IsVisible && ToastOverlay.IsHitTestVisible && ToastTitle.Text == title &&
            ToastDetail.Text == (detail ?? "") && Equals(ToastOverlay.Tag, tone) && _visibleToastKey == backgroundKey) return;
        ToastOverlay.Tag = tone;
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
        ToastOverlay.IsHitTestVisible = true;
        AnimateToast(true);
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

    private int _toastGeneration;
    private void AnimateToast(bool show)
    {
        int generation = ++_toastGeneration;
        ToastOverlay.BeginAnimation(OpacityProperty, null);
        ToastOffset.BeginAnimation(TranslateTransform.YProperty, null);
        if (_closing || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
        {
            if (!show) ToastOverlay.Visibility = Visibility.Collapsed;
            return;
        }
        var duration = new Duration(TimeSpan.FromMilliseconds(show ? 155 : 110));
        var fade = new DoubleAnimation(show ? 0 : 1, show ? 1 : 0, duration);
        if (!show) fade.Completed += (_, _) =>
        {
            if (_toastGeneration == generation) ToastOverlay.Visibility = Visibility.Collapsed;
        };
        ToastOffset.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(show ? -9 : 0, show ? 0 : -5, duration)
            { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        ToastOverlay.BeginAnimation(OpacityProperty, fade);
    }

    private void OnToastExpired(object? sender, EventArgs args) => DismissToast();
    private void OnDismissMessage(object sender, RoutedEventArgs args) => DismissToast();

    internal void DismissToast()
    {
        _toastTimer?.Stop();
        _visibleToastKey = null;
        ToastOverlay.IsHitTestVisible = false;
        if (ToastOverlay.Visibility == Visibility.Visible) AnimateToast(false);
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
