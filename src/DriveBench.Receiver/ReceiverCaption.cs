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

    public static RoutedCommand ToggleMaximize { get; } = new(nameof(ToggleMaximize), typeof(ReceiverCaption));

    internal static void Attach(Window window)
    {
        window.CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand,
            (_, _) => SystemCommands.MinimizeWindow(window)));
        window.CommandBindings.Add(new CommandBinding(ToggleMaximize, (_, _) =>
        {
            if (window.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(window);
            else SystemCommands.MaximizeWindow(window);
        }));
        window.CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand,
            (_, _) => SystemCommands.CloseWindow(window)));
    }
}
