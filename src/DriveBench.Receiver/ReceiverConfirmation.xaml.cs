using System.Windows;
using System.Windows.Controls;

namespace DriveBench.Receiver;

public partial class ReceiverConfirmation : Window
{
    internal ReceiverConfirmation(Window owner, string title, string explanation, string action, bool destructive = false)
        : this(owner, title, new TextBlock { Text = explanation }, action)
    {
        ((TextBlock)DialogBody.Content).Style = (Style)FindResource("Supporting");
        if (destructive) Accept.Style = (Style)FindResource("DestructiveButton");
    }

    internal ReceiverConfirmation(Window owner, string title, FrameworkElement body, string? action = null)
    {
        InitializeComponent();
        Owner = owner;
        Title = Heading.Text = title;
        DialogBody.Content = body;
        Accept.Content = action;
        Actions.Visibility = action == null ? Visibility.Collapsed : Visibility.Visible;
        var referenceWidth = (double)FindResource("ModalWidth");
        if ((double)FindResource("BodySize") > 22) referenceWidth = 660;
        var workArea = MainWindow.MonitorWorkArea(owner);
        Width = Math.Min(referenceWidth, workArea.Width - 32);
        MaxHeight = workArea.Height - 48;
        Loaded += (_, _) =>
        {
            if (action == null) body.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First));
            else Cancel.Focus();
        };
    }

    internal void Choose() => DialogResult = true;

    private void OnAccept(object sender, RoutedEventArgs e) => Choose();
}
