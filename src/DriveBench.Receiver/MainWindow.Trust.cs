using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using DriveBench.Transport;

namespace DriveBench.Receiver;

public partial class MainWindow
{
    private TrustedDeviceStore? _trust;
    private Task _openingTrust = Task.CompletedTask, _trustWrite = Task.CompletedTask;
    private bool _trustFailed, _savingTrust;
    private long _displayedRevision;

    private async Task OpenTrustAsync()
    {
        try
        {
            _trust = await Task.Run(TrustedDeviceStore.OpenUserStore);
            _startup?.Mark(StartupPoint.TrustStoreOpened);
        }
        catch (Exception ex) when (TrustError(ex))
        {
            _trustFailed = true;
            _startup?.Failure("open-trust", ex);
        }
        if (!_closing && TrustedPanel.IsVisible) PopulateTrusted();
    }

    private static bool TrustError(Exception error) => error is IOException or UnauthorizedAccessException or
        CryptographicException or System.ComponentModel.Win32Exception or System.Security.SecurityException;

    private bool CanManage => !_closing && !_savingTrust && _trust != null && _receiver?.View.Connected != true;

    private async Task SaveTrustAsync(Func<TrustedDeviceStore, bool> edit, string success)
    {
        if (_closing || _trust is not { } store || _savingTrust) return;
        _savingTrust = true;
        // Keep the current containers and extent until the committed result is available.
        TrustedPhones.IsEnabled = ReviewPhonesButton.IsEnabled = false;
        try
        {
            var write = Task.Run(() => edit(store));
            _trustWrite = write;
            if (await write)
                ShowToast(ToastTone.Success, success);
            else
                ShowToast(ToastTone.Error, "Saved phones changed", "Disconnect any active phone and review the list again.");
        }
        catch (Exception ex) when (TrustError(ex))
        {
            ShowToast(ToastTone.Error, "Changes weren’t saved", ex is UnauthorizedAccessException
                ? "Windows denied access to saved phones. Check your folder permissions."
                : "Check free space and access to the DriveBench folder. Your previous pairings were kept.");
        }
        finally
        {
            _savingTrust = false;
            _trustWrite = Task.CompletedTask;
            if (!_closing)
            {
                TrustedPhones.IsEnabled = true;
                PopulateTrusted();
            }
        }
    }

    private async void OnRenamePhone(object sender, RoutedEventArgs args)
    {
        if (!CanManage || sender is not FrameworkElement { DataContext: SavedPhone phone }) return;
        var input = new TextBox { Text = phone.Nickname ?? "", MaxLength = 48, Margin = new Thickness(0, 0, 0, 14) };
        AutomationProperties.SetName(input, "Phone nickname");
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = "Leave blank to use the phone’s original name.", TextWrapping = TextWrapping.Wrap });
        content.Children.Add(input);
        var dialog = new ReceiverConfirmation(this, "Rename phone", content);
        var save = new Button { Content = "Save name", HorizontalAlignment = HorizontalAlignment.Left };
        save.Click += (_, _) => dialog.Choose();
        content.Children.Add(save);
        if (!ShowReceiverDialog(dialog)) return;
        var name = input.Text;
        await SaveTrustAsync(store => store.RenamePhone(phone.Revision, phone.Id, name), "Phone name saved");
    }

    private async void OnForgetPhone(object sender, RoutedEventArgs args)
    {
        if (!CanManage || sender is not FrameworkElement { DataContext: SavedPhone phone } ||
            !Confirm("Forget this phone?", $"{phone.Name} will need a new pairing code before it can reconnect.", "Forget phone", destructive: true)) return;
        await SaveTrustAsync(store => store.ForgetPhone(phone.Revision, phone.Id), "1 saved phone removed");
    }

    private static string Removed(int count) => count == 1 ? "1 saved phone removed" : $"{count} saved phones removed";

    private async void OnReviewPhones(object sender, RoutedEventArgs args)
    {
        if (!CanManage) return;
        var review = _trust!.ReviewPhones();
        var content = new StackPanel();
        content.Children.Add(new TextBlock
        {
            Text = review.ProtectedId != null
                ? "Select all includes the most recently connected phone. Uncheck any phones you want to keep."
                : "Select phones to remove. Leave the phones you want to keep unchecked. Different phones can share a name.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        });
        var all = new CheckBox { Content = "Select all", Margin = new Thickness(0, 2, 0, 10) };
        content.Children.Add(all);
        var choices = new StackPanel();
        content.Children.Add(new ScrollViewer { MaxHeight = 230, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = choices });
        var dialog = new ReceiverConfirmation(this, "Manage saved phones", content);
        var remove = new Button { Content = "Review removal", IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 14, 0, 0) };
        remove.Click += (_, _) => dialog.Choose();
        var rows = review.Phones.Select((phone, index) =>
        {
            bool keep = phone.Id == review.ProtectedId;
            var label = new TextBlock { Text = $"{index + 1}. {phone.Nickname ?? phone.Name}" + (keep ? " · Most recently connected" : ""),
                TextWrapping = TextWrapping.Wrap };
            var check = new CheckBox { Content = label, Margin = new Thickness(0, 6, 0, 6) };
            AutomationProperties.SetName(check, label.Text);
            choices.Children.Add(check);
            return (phone.Id, Check: check);
        }).ToArray();
        // Automation can change IsChecked without raising Click. Reflect the
        // aggregate selection without recursively applying it to the rows.
        bool updating = false;
        void SelectionChanged(object sender, RoutedEventArgs args)
        {
            if (updating) return;
            updating = true;
            try
            {
                if (ReferenceEquals(sender, all))
                    foreach (var row in rows)
                        if (row.Check.IsEnabled) row.Check.IsChecked = all.IsChecked;
                int count = rows.Count(row => row.Check.IsChecked == true);
                all.IsChecked = count == rows.Count(row => row.Check.IsEnabled);
                remove.IsEnabled = count > 0;
                remove.Content = count > 0 ? $"Review removal ({count})" : "Review removal";
            }
            finally { updating = false; }
        }
        foreach (var box in rows.Select(row => row.Check).Prepend(all))
        {
            box.Checked += SelectionChanged;
            box.Unchecked += SelectionChanged;
        }
        content.Children.Add(remove);
        if (!ShowReceiverDialog(dialog) || _closing) return;
        var selected = rows.Where(row => row.Check.IsChecked == true).Select(row => row.Id).ToArray();
        bool every = selected.Length == rows.Length;
        bool recent = review.ProtectedId is { } id && selected.Contains(id);
        if (selected.Length == 0 || !Confirm(every ? "Forget all saved phones?" : "Forget selected phones?",
                $"Remove {selected.Length} of {rows.Length} saved phones? Each removed phone will need a new pairing code. Unchecked phones stay paired." +
                (recent ? " This includes your most recently connected phone." : ""),
                "Forget selected", destructive: true)) return;
        await SaveTrustAsync(store => every ? store.ForgetAllPhones(review.Revision) :
            store.ForgetSelected(review.Revision, selected, includeRecent: recent), Removed(selected.Length));
    }
}
