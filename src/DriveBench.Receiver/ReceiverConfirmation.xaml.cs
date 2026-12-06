using System.Windows;

namespace DriveBench.Receiver;

public partial class ReceiverConfirmation : Window
{
    internal ReceiverConfirmation(Window owner, string title, string explanation, string action, bool destructive = false)
    {
        InitializeComponent();
        Owner = owner;
        Width = Math.Min(Width, owner.ActualWidth > 0 ? owner.ActualWidth : Width);
        if ((double)FindResource("BodySize") > 21)
        {
            Width = Math.Min((double)FindResource("LargeTextDialogWidth"), MainWindow.MonitorWorkAreaWidth(owner));
            DialogBody.SetResourceReference(MarginProperty, "LargeTextDialogInset");
            Heading.Style = (Style)FindResource("GroupTitle");
        }
        ReceiverCaption.Attach(this);
        Title = Heading.Text = title;
        Explanation.Text = explanation;
        Accept.Content = action;
        if (destructive) Accept.Style = (Style)FindResource("DestructiveButton");
        Loaded += (_, _) => Cancel.Focus();
    }

    private void OnAccept(object sender, RoutedEventArgs e) => DialogResult = true;
}
