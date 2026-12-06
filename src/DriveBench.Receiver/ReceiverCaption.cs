using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace DriveBench.Receiver;

public sealed class ReceiverCaption : Control
{
    public static readonly DependencyProperty ShowMinimizeProperty =
        DependencyProperty.Register(nameof(ShowMinimize), typeof(bool), typeof(ReceiverCaption), new PropertyMetadata(true));

    public bool ShowMinimize
    {
        get => (bool)GetValue(ShowMinimizeProperty);
        set => SetValue(ShowMinimizeProperty, value);
    }

    internal static void Attach(Window window, Action? fitWorkArea = null)
    {
        window.CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand,
            (_, _) => SystemCommands.MinimizeWindow(window)));
        window.CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand,
            (_, _) => SystemCommands.CloseWindow(window)));
        window.SourceInitialized += (_, _) =>
            (PresentationSource.FromVisual(window) as HwndSource)?.AddHook(WindowMessage);

        IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int systemCommand = 0x0112, maximize = 0xf030, exitSizeMove = 0x0232;
            if (message == systemCommand && (wParam.ToInt64() & 0xfff0) == maximize) handled = true;
            if (message == exitSizeMove && fitWorkArea != null) window.Dispatcher.InvokeAsync(fitWorkArea);
            return IntPtr.Zero;
        }
    }
}
