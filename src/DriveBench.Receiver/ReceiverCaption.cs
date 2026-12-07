using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DriveBench.Receiver;

public sealed class ReceiverCaption : Control
{
    public static readonly DependencyProperty CompactProperty =
        DependencyProperty.Register(nameof(Compact), typeof(bool), typeof(ReceiverCaption));

    public bool Compact
    {
        get => (bool)GetValue(CompactProperty);
        set => SetValue(CompactProperty, value);
    }

    internal static void Attach(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(window) is System.Windows.Interop.HwndSource source)
                source.AddHook(BlockMaximize);
        };
        window.CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand,
            (_, _) => SystemCommands.MinimizeWindow(window)));
        window.CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand,
            (_, _) => SystemCommands.CloseWindow(window)));
    }
    private static IntPtr BlockMaximize(IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int SystemCommand = 0x0112, Maximize = 0xf030, CaptionDoubleClick = 0x00a3, Caption = 2;
        handled = message == SystemCommand && (wParam.ToInt64() & 0xfff0) == Maximize ||
            message == CaptionDoubleClick && wParam.ToInt64() == Caption;
        return IntPtr.Zero;
    }
}
