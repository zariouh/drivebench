using System.Windows;

namespace DriveBench.Receiver;

public partial class ReceiverConfirmation : Window
{
    internal ReceiverConfirmation(Window owner, string title, string explanation, string action)
    {
        InitializeComponent();
        Owner = owner;
        Title = Heading.Text = title;
        Explanation.Text = explanation;
        Accept.Content = action;
        Loaded += (_, _) => Cancel.Focus();
    }

    private void OnAccept(object sender, RoutedEventArgs e) => DialogResult = true;
}
