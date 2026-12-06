using System.Windows;

namespace DriveBench.Receiver;

public partial class ReceiverConfirmation : Window
{
    internal ReceiverConfirmation(Window owner, string title, string explanation, string action, bool destructive = false)
    {
        InitializeComponent();
        Owner = owner;
        Width = Math.Min(Width, owner.ActualWidth > 0 ? owner.ActualWidth : Width);
        ReceiverCaption.Attach(this);
        Title = Heading.Text = title;
        Explanation.Text = explanation;
        Accept.Content = action;
        if (destructive) Accept.Style = (Style)FindResource("DestructiveButton");
        Loaded += (_, _) => Cancel.Focus();
    }

    private void OnAccept(object sender, RoutedEventArgs e) => DialogResult = true;
}
