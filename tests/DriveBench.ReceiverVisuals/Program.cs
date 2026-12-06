using System.IO;
using System.Net;
using System.Reflection;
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
        Theme(ReceiverTheme.Dark);
        Find<TextBlock>("TransportLabel").Text = "LOCAL NETWORK";
        Find<TextBlock>("SetupHint").Text = "Scan a pairing code in DriveBench on Android.";
        Find<ComboBox>("Adapters").Visibility = Visibility.Collapsed;
        Capture("01-first-launch");
        AssertCentred(Find<Button>("ExplicitPairButton"));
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
        var adapters = Find<ComboBox>("Adapters");
        var adapter = new ReceiverAdapter("usb-one", IPAddress.Parse("192.168.41.1"), "Local network adapter with a long descriptive name", null);
        adapters.ItemsSource = new[] { adapter, adapter with { Id = "two", Name = "Ethernet 2", Address = IPAddress.Parse("192.168.42.1") } };
        adapters.Visibility = Visibility.Visible;
        Capture("20-network-adapter-selection");
        adapters.Visibility = Visibility.Collapsed;
        if (ReceiverAdapter.SelectRemembered([adapter], new(true, "USB-ONE", null, false)) != adapter ||
            ReceiverAdapter.SelectRemembered([adapter, adapter with { Address = IPAddress.Parse("192.168.42.1") }], new(true, "USB-ONE", null, false)) != null ||
            ReceiverAdapter.SelectRemembered([adapter], new(true, "different-adapter", null, false)) != null ||
            ReceiverAdapter.SelectRemembered([adapter], new(false, "USB-ONE", null, false)) != null)
            throw new InvalidOperationException("Remembered adapter must match identity and must have an unambiguous address and network.");

        Page("SettingsPanel");
        Capture("02-settings");
        Invoke("OnTrustedDevices", window, new RoutedEventArgs());
        Capture("03-saved-phones");
        Page("HelpPanel");
        Capture("04-help");
        Theme(ReceiverTheme.Light);
        Capture("29-light-help");
        Page("SettingsPanel");
        Capture("30-light-settings");
        Theme(ReceiverTheme.Dark);
        Page("ConnectionPanel");
        State("05-waiting", false, false, OutputReadback.Matches);
        State("06-preparing", true, false, OutputReadback.Verifying);
        State("21-connecting", true, false, OutputReadback.Verifying, authenticating: true);
        State("07-controls-active", true, true, OutputReadback.Matches);
        Find<Expander>("ControlsPreview").IsExpanded = true;
        Invoke("PresentControls", new ObservedController(0x10, 35, 127, -6000, 0, 0, 0, 0));
        Capture("22-controls-preview");
        Invoke("PresentControls", new object?[] { null });
        Capture("23-preview-unavailable");
        Find<Expander>("ControlsPreview").IsExpanded = false;
        State("08-input-interruption", true, false, OutputReadback.Matches, recovering: true);
        State("09-verification-unavailable", true, true, OutputReadback.VerificationUnavailable);
        State("10-mismatch", false, false, OutputReadback.PersistentMismatch);
        State("11-controller-unavailable", true, false, OutputReadback.Unavailable, available: false);
        State("12-host-recovery", true, false, OutputReadback.Unavailable, available: false, hostRecovery: true);
        State("13-usb-disconnected", false, false, OutputReadback.Matches, usbLost: true);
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
        AssertCentred(Find<Button>("DisconnectButton"));
        ReceiverAppearance.Apply(app.Resources, ReceiverTheme.Dark, scale: 200);
        Capture("28-text-200-compact");
        AssertCentred(Find<Button>("DisconnectButton"));
        Theme(ReceiverTheme.Dark);

        window.Width = 800;
        window.Height = 520;
        State("31-expanded", true, true, OutputReadback.Matches);
        window.Width = 736;
        window.Height = 480;
        using var data = QRCodeGenerator.GenerateQrCode("DriveBench visual fixture only", QRCodeGenerator.ECCLevel.Q);
        using var qr = new PngByteQRCode(data);
        using var image = new MemoryStream(qr.GetGraphic(6));
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = image;
        bitmap.EndInit();
        Find<Image>("PairQr").Source = bitmap;
        Find<TextBlock>("PairMethod").Text = "WI-FI / LOCAL NETWORK";
        Find<TextBlock>("QrCaption").Text = "Expires in 54 seconds";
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
        var compactScroll = Find<ScrollViewer>("BodyScroll");
        var qrBottom = compactQr.TranslatePoint(new Point(0, compactQr.ActualHeight), compactScroll).Y;
        var copyBottom = compactCopy.TranslatePoint(new Point(0, compactCopy.ActualHeight), compactScroll).Y;
        if (Math.Max(qrBottom, copyBottom) > compactScroll.ViewportHeight || !Find<Button>("CancelPairingButton").IsVisible)
            throw new InvalidOperationException("Compact pairing hid the QR or a pairing action.");
        AssertCentred(compactCopy);
        AssertCentred(Find<Button>("CancelPairingButton"));
        window.Width = 736;
        window.Height = 480;
        Find<Border>("QrFrame").Visibility = Visibility.Collapsed;
        Find<Border>("QrCard").Visibility = Visibility.Collapsed;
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
        Page("HelpPanel");
        Capture("26-recording-on");
        var owner = window;
        CaptureConfirmation(owner);
        window = owner;
        window.Close();
        Paint();

        void CaptureConfirmation(Window owner)
        {
            var dialog = new ReceiverConfirmation(owner, "Start timing recording?", "Receiver must restart to enable compact Windows timing. The phone will disconnect. Reconnect it from DriveBench on Android when Receiver is ready.", "Start and restart");
            dialog.Loaded += (_, _) => Dispatcher.CurrentDispatcher.InvokeAsync(() =>
            {
                if (!((Button)dialog.FindName("Cancel")).IsKeyboardFocused)
                    throw new InvalidOperationException("Confirmation did not focus its safe action.");
                AssertCentred((Button)dialog.FindName("Accept"));
                SaveVisual((FrameworkElement)dialog.Content, "27-recording-confirmation", 350, 90);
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
            SaveVisual((FrameworkElement)window.Content, name, 350, 270);
        }

        void SaveVisual(FrameworkElement root, string name, double width, double height)
        {
            root.UpdateLayout();
            if (root.ActualWidth < width || root.ActualHeight < height) throw new InvalidOperationException("Window did not render");
            var screenshot = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * 2), (int)Math.Ceiling(root.ActualHeight * 2),
                192, 192, PixelFormats.Pbgra32);
            screenshot.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(screenshot));
            using var file = File.Create(Path.Combine(args[0], name + ".png"));
            encoder.Save(file);
        }
    }

    private static void AssertCentred(Button button)
    {
        button.ApplyTemplate();
        var border = (Border?)button.Template.FindName("Border", button);
        if (border?.Child is not AccessText label || label.ActualWidth <= 0)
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
