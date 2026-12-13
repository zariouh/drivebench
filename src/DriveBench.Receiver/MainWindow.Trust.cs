using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace DriveBench.Receiver;

public partial class MainWindow
{
    private void OnRenamePhone(object sender, RoutedEventArgs args)
    {
        if (_receiver is not { View.Connected: false } receiver ||
            sender is not FrameworkElement { DataContext: SavedPhone phone }) return;
        var input = new TextBox { Text = phone.Nickname ?? "", MaxLength = 48, Margin = new Thickness(0, 0, 0, 14) };
        AutomationProperties.SetName(input, "Phone nickname");
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = "Leave blank to use the phone’s original name.", TextWrapping = TextWrapping.Wrap });
        content.Children.Add(input);
        var dialog = new ReceiverConfirmation(this, "Rename phone", content);
        var save = new Button { Content = "Save name", HorizontalAlignment = HorizontalAlignment.Left };
        save.Click += (_, _) => dialog.Choose();
        content.Children.Add(save);
        if (!ShowReceiverDialog(dialog) || _closing || !ReferenceEquals(receiver, _receiver)) return;
        try
        {
            SetText(TrustStatus, receiver.RenameTrustedPhone(phone.Id, input.Text) ? "Phone name saved." : "Disconnect the phone and try again.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        { SetText(TrustStatus, "Could not save the name. The previous name was retained."); }
        PopulateTrusted();
    }

    private void OnReviewPhones(object sender, RoutedEventArgs args)
    {
        if (_receiver is not { View.Connected: false, LastAuthenticatedPhone: { } keptId } receiver) return;
        var phones = receiver.TrustedPhones;
        var kept = phones.FirstOrDefault(p => p.Id == keptId);
        if (kept == null || phones.Length < 2) return;
        var content = new StackPanel();
        content.Children.Add(new TextBlock
        {
            Text = $"Keeping {kept.Nickname ?? kept.Name}, the phone that connected most recently. Select only entries you recognize as obsolete. Phones can share a name.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14)
        });
        var choices = new StackPanel();
        content.Children.Add(new ScrollViewer { MaxHeight = 210, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = choices });
        var dialog = new ReceiverConfirmation(this, "Review saved phones", content);
        var remove = new Button { Content = "Review removal", IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 14, 0, 0) };
        remove.Click += (_, _) => dialog.Choose();
        var rows = phones.Where(p => p.Id != keptId).Select((p, index) =>
        {
            var check = new CheckBox { Content = $"{index + 1}. {p.Nickname ?? p.Name}", Margin = new Thickness(0, 4, 0, 4) };
            check.Checked += (_, _) => remove.IsEnabled = true;
            check.Unchecked += (_, _) => remove.IsEnabled = choices.Children.OfType<CheckBox>().Any(c => c.IsChecked == true);
            choices.Children.Add(check);
            return (Phone: p, Check: check);
        }).ToArray();
        content.Children.Add(remove);
        if (!ShowReceiverDialog(dialog) || _closing) return;
        var selected = rows.Where(row => row.Check.IsChecked == true).Select(row => row.Phone.Id).ToArray();
        if (selected.Length == 0 || !Confirm("Forget selected phones?",
                $"{selected.Length} selected pairing(s) will be revoked. The phone you just connected and every unchecked phone will stay paired.",
                "Forget selected", destructive: true) || _closing || !ReferenceEquals(receiver, _receiver)) return;
        try
        {
            SetText(TrustStatus, receiver.RevokeSelectedTrustedPhones(keptId, selected)
                ? "Selected phone credentials revoked." : "Saved phones changed. Reconnect the phone you want to keep, then try again.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        { SetText(TrustStatus, "Could not save revocation. Existing trust was retained."); }
        PopulateTrusted();
    }
}
