using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DriveBench.Core;
using DriveBench.Receiver;
using DriveBench.Transport;
using QRCoder;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--study", var study]) { CompositionStudy.Render(study); return; }
        if (args is ["--drive", var host, var results]) { ReceiverUiWorkload.Run(host, results); return; }
        if (args is ["--find-network", var path]) { FindNetwork(path); return; }
        if (args.Length != 1) throw new ArgumentException("Provide the screenshot directory.");
        Directory.CreateDirectory(args[0]);
        var app = new Application();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/DriveBench.Receiver;component/Themes/Controls.xaml", UriKind.Relative)
        });
        var window = new MainWindow(new(null, null, null), loadConnection: false);
        window.Show();
        Paint();
        VerifyWindowCommands(window);
        Theme(ReceiverTheme.Dark);
        Find<TextBlock>("TransportLabel").Text = "LOCAL NETWORK";
        Find<TextBlock>("SetupHint").Text = "Scan a pairing code in DriveBench on Android.";
        Find<Button>("Adapters").Visibility = Visibility.Collapsed;
        Capture("01-first-launch");
        AssertCentred(Find<Button>("ExplicitPairButton"));
        AssertPrimaryInk(Find<Button>("ExplicitPairButton"));
        Theme(ReceiverTheme.Light);
        Capture("38-light-first-launch");
        AssertPrimaryInk(Find<Button>("ExplicitPairButton"));
        Theme(ReceiverTheme.Dark);
        AssertCentred(Find<Button>("StartButton"));
        Find<RadioButton>("UsbChoice").IsChecked = true;
        Find<TextBlock>("TransportLabel").Text = "DIRECT USB";
        Find<TextBlock>("Status").Text = "Connect over USB";
        Find<TextBlock>("StatusHint").Text = "Connect the phone directly with a data cable and enable USB tethering.";
        Find<TextBlock>("SetupHint").Text = "No USB tethering adapter detected. Check the cable and phone settings.";
        Find<Button>("ExplicitPairButton").IsEnabled = false;
        Capture("18-usb-setup");
        Find<TextBlock>("SetupHint").Text = "USB adapter detected. Waiting for a usable tethering address.";
        Capture("19-usb-awaiting-address");
        Find<RadioButton>("LocalChoice").IsChecked = true;
        Find<TextBlock>("TransportLabel").Text = "LOCAL NETWORK";
        Find<TextBlock>("Status").Text = "Connect your phone";
        Find<TextBlock>("StatusHint").Text = "Connect this PC and your phone to the same local network or hotspot.";
        Find<TextBlock>("SetupHint").Text = "Choose the adapter connected to the phone’s network.";
        var adapter = new ReceiverAdapter("usb-one", IPAddress.Parse("192.168.41.1"), "Local network adapter with a long descriptive name", null);
        var options = Enumerable.Range(1, 40).Select(i =>
            adapter with { Id = $"nic-{i}", Name = i == 1 ? adapter.Name : $"Ethernet {i}" }).ToArray();
        Invoke("SetAdapterChoices", options, null);
        Invoke("OnShowAdapters", window, new RoutedEventArgs());
        Capture("20-network-adapter-selection");
        var adapterPage = Find<ReceiverPage>("AdapterPanel");
        var useAdapter = Find<Button>("UseAdapter");
        if (!adapterPage.IsVisible || !useAdapter.IsVisible)
            throw new InvalidOperationException($"Adapter chooser after layout: {adapterPage.Visibility}, {adapterPage.IsVisible}, " +
                $"page {adapterPage.PageIndex + 1}/{adapterPage.PageCount}, action {useAdapter.Visibility}, {useAdapter.IsVisible}.");
        if (File.ReadAllBytes(Path.Combine(args[0], "20-network-adapter-selection.png")).AsSpan()
            .SequenceEqual(File.ReadAllBytes(Path.Combine(args[0], "19-usb-awaiting-address.png"))))
            throw new InvalidOperationException("The native adapter screenshot retained the preceding setup frame.");
        for (int i = 1; i < 40; i++) Invoke("OnNextAdapter", window, new RoutedEventArgs());
        if (Find<TextBlock>("AdapterCount").Text != "Adapter 40 of 40" || Find<Button>("NextAdapter").IsEnabled)
            throw new InvalidOperationException("A long adapter list could not reach its last page.");
        Invoke("OnUseAdapter", window, new RoutedEventArgs());
        if ((ReceiverAdapter?)typeof(MainWindow).GetField("_selectedAdapter", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window) != options[^1])
            throw new InvalidOperationException("Pagination lost the selected adapter.");
        Find<Button>("Adapters").Visibility = Visibility.Collapsed;
        if (ReceiverAdapter.SelectRemembered([adapter], new(true, "USB-ONE", null, false)) != adapter ||
            ReceiverAdapter.SelectRemembered([adapter, adapter with { Address = IPAddress.Parse("192.168.42.1") }], new(true, "USB-ONE", null, false)) != null ||
            ReceiverAdapter.SelectRemembered([adapter], new(true, "different-adapter", null, false)) != null ||
            ReceiverAdapter.SelectRemembered([adapter], new(false, "USB-ONE", null, false)) != null)
            throw new InvalidOperationException("Remembered adapter must match identity and must have an unambiguous address and network.");

        Page("SettingsPanel");
        Capture("02-settings");
        Invoke("OnTrustedDevices", window, new RoutedEventArgs());
        Capture("03-saved-phones");
        typeof(MainWindow).GetField("_savedPhones", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window,
            Enumerable.Range(1, 40).Select(i => new TrustedDeviceStore.Phone($"id-{i}",
                $"Controller phone {i} with a long display name")).ToArray());
        Invoke("DisplayPhone");
        for (int i = 1; i < 40; i++) Invoke("OnNextPhone", window, new RoutedEventArgs());
        if (Find<TextBlock>("TrustedCount").Text != "Phone 40 of 40" || Find<Button>("NextPhone").IsEnabled)
            throw new InvalidOperationException("Saved-phone pagination did not reach the last item.");
        Capture("36-saved-phones-populated");
        Page("HelpPanel");
        Capture("04-help");
        Theme(ReceiverTheme.Light);
        Capture("29-light-help");
        Page("SettingsPanel");
        Capture("30-light-settings");
        ReceiverAppearance.Apply(app.Resources, ReceiverTheme.System, highContrast: true);
        var appearance = Find<ComboBox>("ThemePicker");
        appearance.IsDropDownOpen = true;
        Paint();
        foreach (ComboBoxItem item in appearance.Items)
        {
            var marker = (System.Windows.Shapes.Path)item.Template.FindName("SelectionMark", item);
            bool shown = marker.Visibility == Visibility.Visible;
            if (shown != item.IsSelected || !ReferenceEquals(marker.Stroke, SystemColors.HighlightBrush))
                throw new InvalidOperationException("Appearance did not distinguish the selected option in high contrast.");
        }
        NativeCapture.SavePopup((ComboBoxItem)appearance.SelectedItem, Path.Combine(args[0], "39-appearance-menu-contrast.png"));
        appearance.IsDropDownOpen = false;
        Theme(ReceiverTheme.Dark);
        Page("ConnectionPanel");
        State("05-waiting", false, false, OutputReadback.Matches);
        State("06-preparing", true, false, OutputReadback.Verifying);
        State("21-connecting", true, false, OutputReadback.Verifying, authenticating: true);
        State("07-controls-active", true, true, OutputReadback.Matches);
        Page("PreviewPanel");
        Invoke("PresentControls", new ObservedController(0x10, 35, 127, -6000, 0, 0, 0, 0));
        Capture("22-controls-preview");
        Invoke("PresentControls", new object?[] { null });
        Capture("23-preview-unavailable");
        Page("ConnectionPanel");
        State("08-input-interruption", true, false, OutputReadback.Matches, recovering: true);
        State("09-verification-unavailable", true, true, OutputReadback.VerificationUnavailable);
        State("10-mismatch", false, false, OutputReadback.PersistentMismatch);
        State("11-controller-unavailable", true, false, OutputReadback.Unavailable, available: false);
        State("12-host-recovery", true, false, OutputReadback.Unavailable, available: false, hostRecovery: true);
        State("13-usb-disconnected", false, false, OutputReadback.Matches, usbLost: true);
        if (Find<TextBlock>("TransportLabel").Text != "Direct USB" ||
            !Find<Button>("FixConnectionButton").IsVisible || Find<Button>("NewQrButton").IsVisible)
            throw new InvalidOperationException("USB loss displayed the wrong transport.");
        Theme(ReceiverTheme.Light);
        State("14-light-controls-active", true, true, OutputReadback.Matches);
        Theme(ReceiverTheme.Dark);
        window.Width = 424;
        window.Height = 380;
        State("15-compact", true, true, OutputReadback.Matches);
        var peer = new ButtonAutomationPeer(Find<Button>("DisconnectButton"));
        if (peer.GetName() != "Disconnect phone") throw new InvalidOperationException("Missing Disconnect phone accessibility name.");
        ReceiverAppearance.Apply(app.Resources, ReceiverTheme.System, highContrast: true);
        Capture("24-system-contrast-brushes");
        ReceiverAppearance.Apply(app.Resources, ReceiverTheme.Dark, scale: 150);
        Capture("25-text-150-compact");
        CaptureAllPages("25-text-150", "SessionPanel");
        ReceiverAppearance.Apply(app.Resources, ReceiverTheme.Dark, scale: 200);
        Capture("28-text-200-compact");
        CaptureAllPages("28-text-200", "SessionPanel");
        Page("HelpPanel");
        CaptureAllPages("34-help-text-200", "HelpPanel");
        Page("SettingsPanel");
        CaptureAllPages("35-settings-text-200", "SettingsPanel");
        Theme(ReceiverTheme.Dark);
        window.Width = 528;
        window.Height = 428;
        Page("ConnectionPanel");
        using var data = QRCodeGenerator.GenerateQrCode("DriveBench visual fixture only", QRCodeGenerator.ECCLevel.Q);
        using var qr = new PngByteQRCode(data);
        using var image = new MemoryStream(qr.GetGraphic(6));
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = image;
        bitmap.EndInit();
        Find<Image>("PairQr").Source = bitmap;
        Find<TextBlock>("PairMethod").Text = "Local network";
        Find<TextBlock>("QrCaption").Text = "0:54 left";
        Page("PairPanel");
        Capture("16-pairing");
        Theme(ReceiverTheme.Light);
        Capture("32-light-pairing");
        Theme(ReceiverTheme.Dark);
        window.Width = 424;
        window.Height = 380;
        Capture("33-compact-pairing");
        var compactQr = Find<Border>("QrFrame");
        var compactCopy = Find<Button>("CopyButton");
        var compactPage = Find<ReceiverPage>("PairPanel");
        var qrBottom = compactQr.TranslatePoint(new Point(0, compactQr.ActualHeight), compactPage).Y;
        var copyBottom = compactCopy.TranslatePoint(new Point(0, compactCopy.ActualHeight), compactPage).Y;
        if (Math.Max(qrBottom, copyBottom) > compactPage.ActualHeight || !Find<Button>("CancelPairingButton").IsVisible)
            throw new InvalidOperationException("Compact pairing hid the QR or a pairing action.");
        AssertCentred(compactCopy);
        AssertCentred(Find<Button>("CancelPairingButton"));
        ReceiverAppearance.Apply(app.Resources, ReceiverTheme.Dark, scale: 200);
        Invoke("UpdateComposition");
        CaptureAllPages("37-pairing-text-200", "PairPanel");
        window.Width = 528;
        window.Height = 344;
        CaptureAllPages("40-pairing-short-work-area", "PairPanel");
        Paint();
        if (!Find<Image>("PairQr").IsVisible || !Find<Button>("CancelPairingButton").IsVisible)
            throw new InvalidOperationException("Short work area hid the pairing QR or cancellation.");
        CaptureConfirmation(window, "41-short-recording-confirmation.png", maximumHeight: 344);
        Theme(ReceiverTheme.Dark);
        Invoke("UpdateComposition");
        window.Width = 528;
        window.Height = 428;
        Find<Border>("QrFrame").Visibility = Visibility.Collapsed;
        Find<StackPanel>("QrCard").Visibility = Visibility.Collapsed;
        Find<Button>("CopyButton").Visibility = Visibility.Collapsed;
        Find<Button>("RegenerateButton").Visibility = Visibility.Visible;
        Find<TextBlock>("PairTitle").Text = "Pairing code expired";
        Find<StackPanel>("PairInstructions").Visibility = Visibility.Collapsed;
        Find<TextBlock>("PairNotice").Text = "This code is no longer valid. Generate a new one to continue.";
        Find<TextBlock>("PairNotice").Visibility = Visibility.Visible;
        Capture("17-expired");
        var recordingWindow = new MainWindow(new(Path.GetTempPath(), null, null), loadConnection: false);
        Theme(ReceiverTheme.Dark);
        recordingWindow.Show();
        window.Close();
        window = recordingWindow;
        Page("RecordingPanel");
        Capture("26-recording-on");
        var owner = window;
        CaptureConfirmation(owner);
        window = owner;
        window.Close();
        Paint();

        void CaptureConfirmation(Window owner, string file = "27-recording-confirmation.png",
            double maximumHeight = double.PositiveInfinity)
        {
            var dialog = new ReceiverConfirmation(owner, "Start timing recording?", "Receiver must restart to enable compact Windows timing. The phone will disconnect. Reconnect it from DriveBench on Android when Receiver is ready.", "Start and restart");
            dialog.Loaded += (_, _) => Dispatcher.CurrentDispatcher.InvokeAsync(() =>
            {
                if (!((Button)dialog.FindName("Cancel")).IsKeyboardFocused)
                    throw new InvalidOperationException("Confirmation did not focus its safe action.");
                if (dialog.ActualHeight > maximumHeight)
                    throw new InvalidOperationException($"The recording confirmation measured {dialog.ActualHeight:F1} DIP in a {maximumHeight:F1} DIP work area.");
                AssertCentred((Button)dialog.FindName("Accept"));
                NativeCapture.Save(dialog, Path.Combine(args[0], file));
                dialog.Close();
            });
            dialog.ShowDialog();
        }

        void Theme(ReceiverTheme theme) => ReceiverAppearance.Apply(app.Resources, theme);
        T Find<T>(string name) where T : class =>
            window.FindName(name) as T ?? throw new InvalidOperationException($"Missing visual {name}");
        void Invoke(string method, params object?[] values) =>
            (typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(method)).Invoke(window, values);
        void Page(string panel) => Invoke("ShowPage", Find<FrameworkElement>(panel));

        void State(string name, bool connected, bool armed, OutputReadback readback,
            bool recovering = false, bool available = true, bool hostRecovery = false, bool usbLost = false, bool authenticating = false)
        {
            var view = new ReceiverView("", connected, armed, true, 1, 0, 0, 0, recovering)
                { Authenticating = authenticating, PhoneName = connected ? "Controller phone" : null };
            var snapshot = ReceiverPresentation.From(view, new(available, available && !armed, ""), readback,
                false, hostRecovery, usbLost, ReceiverIdentityHealth.Valid);
            Invoke("ApplyPresentation", snapshot, view, readback);
            if (Find<TextBlock>("Status").Text != snapshot.Headline) throw new InvalidOperationException("Presenter mismatch");
            Capture(name);
        }

        void Capture(string name)
        {
            Paint();
            NativeCapture.Save(window, Path.Combine(args[0], name + ".png"));
        }

        void CaptureAllPages(string name, string panel)
        {
            var page = Find<ReceiverPage>(panel);
            Paint();
            if (page.LargestSection > page.ActualHeight + 1)
                throw new InvalidOperationException($"{panel} contains a {page.LargestSection:F1} DIP section in {page.ActualHeight:F1} DIP.");
            for (int i = 0; i < page.PageCount; i++)
            {
                page.SelectPage(i);
                Capture($"{name}-{i + 1}");
                foreach (UIElement item in page.Children)
                {
                    if (item.Visibility != Visibility.Visible) continue;
                    var y = item.TranslatePoint(default, page).Y;
                    if (y < -1 || y + item.RenderSize.Height > page.ActualHeight + 1)
                        throw new InvalidOperationException($"{panel} page {i + 1} clipped a visible section.");
                }
            }
            page.SelectPage(0);
        }
    }

    private static void VerifyWindowCommands(Window window)
    {
        const int windowStyle = -16, maximizeBox = 0x00010000, systemMenu = 0x00080000;
        const int systemCommand = 0x0112, maximize = 0xf030, minimize = 0xf020, restore = 0xf120;
        IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        int style = GetWindowLong(hwnd, windowStyle);
        if ((style & maximizeBox) != 0 || (style & systemMenu) == 0)
            throw new InvalidOperationException("Receiver native caption capability is incorrect.");
        SendMessage(hwnd, systemCommand, maximize, IntPtr.Zero);
        SendMessage(hwnd, 0x00a3, 2, IntPtr.Zero); // Native caption double-click.
        if (window.WindowState == WindowState.Maximized)
            throw new InvalidOperationException("A native command maximized Receiver.");
        SendMessage(hwnd, systemCommand, minimize, IntPtr.Zero);
        if (window.WindowState != WindowState.Minimized)
            throw new InvalidOperationException("Receiver did not minimize.");
        SendMessage(hwnd, systemCommand, restore, IntPtr.Zero);
        if (window.WindowState != WindowState.Normal)
            throw new InvalidOperationException("Receiver did not restore.");
        Paint();
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    private static void AssertPrimaryInk(Button button)
    {
        var text = FindAccessText(button) ?? throw new InvalidOperationException("The primary action has no text renderer.");
        if (text.Foreground is not SolidColorBrush ink ||
            button.FindResource("AccentTextBrush") is not SolidColorBrush intended || ink.Color != intended.Color)
            throw new InvalidOperationException("Primary text inherited the ordinary text color instead of the accent foreground.");

        static AccessText? FindAccessText(DependencyObject control)
        {
            if (control is AccessText text) return text;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(control); i++)
                if (FindAccessText(VisualTreeHelper.GetChild(control, i)) is { } child) return child;
            return null;
        }
    }

    private static void AssertCentred(Button button)
    {
        button.ApplyTemplate();
        var border = (Border?)button.Template.FindName("Border", button);
        if (border?.Child is not ContentPresenter label || label.ActualWidth <= 0)
            throw new InvalidOperationException($"The visible button {button.Name} has no arranged label.");
        var offset = label.TranslatePoint(default, button);
        if (Math.Abs(button.ActualWidth - 2 * offset.X - label.ActualWidth) > 2 ||
            Math.Abs(button.ActualHeight - 2 * offset.Y - label.ActualHeight) > 2)
            throw new InvalidOperationException($"Visible label is not centrally arranged in {button.Name}.");
    }

    private static void Paint() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void FindNetwork(string path)
    {
        var candidates = ReceiverAdapter.Enumerate(false).Candidates;
        foreach (var group in candidates.GroupBy(a => a.Id).Where(group => group.Count() == 1))
        {
            var adapter = group.Single();
            if (ReceiverAdapter.ReadNetworkId(adapter.Id) is not { } network) continue;
            var saved = new RememberedConnection(false, adapter.Id, network, false);
            if (ReceiverAdapter.SelectRemembered(candidates, saved) != adapter)
                throw new InvalidOperationException("The model could not revalidate the current Windows network identity.");
            File.WriteAllText(path, JsonSerializer.Serialize(new { AdapterId = adapter.Id, Address = adapter.Address.ToString(), NetworkId = network }));
            Console.WriteLine("PASS: queried and revalidated the same Windows network identifier via typed NLM interop.");
            return;
        }
        throw new InvalidOperationException($"No local IPv4 adapter had an unambiguous Windows network identity ({candidates.Length} address candidates).");
    }
}
