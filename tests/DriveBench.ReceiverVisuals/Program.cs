using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DriveBench.Receiver;
using DriveBench.Transport;
using QRCoder;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Provide the screenshot directory.");
        Directory.CreateDirectory(args[0]);
        var app = new Application();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/DriveBench.Receiver;component/Themes/Controls.xaml", UriKind.Relative)
        });
        var window = new MainWindow();
        window.Show();
        Paint();
        Theme(ReceiverTheme.Dark);
        Capture("01-first-launch");

        Page("SettingsPanel");
        Capture("02-settings");
        Page("TrustedPanel");
        Capture("03-saved-phones");
        Page("HelpPanel");
        Capture("04-help");
        Page("ConnectionPanel");
        State("05-waiting", false, false, OutputReadback.Matches);
        State("06-preparing", true, false, OutputReadback.Verifying);
        State("07-controls-active", true, true, OutputReadback.Matches);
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

        window.Width = 704;
        window.Height = 456;
        using var data = QRCodeGenerator.GenerateQrCode("DriveBench visual fixture only", QRCodeGenerator.ECCLevel.Q);
        using var qr = new PngByteQRCode(data);
        using var image = new MemoryStream(qr.GetGraphic(6));
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = image;
        bitmap.EndInit();
        Find<Image>("PairQr").Source = bitmap;
        Find<TextBlock>("QrCaption").Text = "Expires in 54 seconds";
        Page("PairPanel");
        Capture("16-pairing");
        Find<Border>("QrFrame").Visibility = Visibility.Collapsed;
        Find<Button>("CopyButton").Visibility = Visibility.Collapsed;
        Find<Button>("RegenerateButton").Visibility = Visibility.Visible;
        Find<TextBlock>("PairTitle").Text = "Pairing code expired";
        Find<TextBlock>("QrCaption").Text = "Generate a new code to continue.";
        Capture("17-expired");
        window.Close();
        Paint();

        void Theme(ReceiverTheme theme) => ReceiverAppearance.Apply(app.Resources, theme);
        T Find<T>(string name) where T : class =>
            window.FindName(name) as T ?? throw new InvalidOperationException($"Missing visual {name}");
        void Invoke(string method, params object[] values) =>
            (typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(method)).Invoke(window, values);
        void Page(string panel) => Invoke("ShowPage", Find<FrameworkElement>(panel));

        void State(string name, bool connected, bool armed, OutputReadback readback,
            bool recovering = false, bool available = true, bool hostRecovery = false, bool usbLost = false)
        {
            var view = new ReceiverView("", connected, armed, true, 1, 0, 0, 0, recovering);
            var snapshot = ReceiverPresentation.From(view, new(available, available && !armed, ""), readback,
                false, hostRecovery, usbLost, ReceiverIdentityHealth.Valid);
            Invoke("ApplyPresentation", snapshot, view, readback);
            if (Find<TextBlock>("Status").Text != snapshot.Headline) throw new InvalidOperationException("Presenter mismatch");
            Capture(name);
        }

        void Capture(string name)
        {
            Paint();
            var root = (FrameworkElement)window.Content;
            root.UpdateLayout();
            if (root.ActualWidth < 350 || root.ActualHeight < 270) throw new InvalidOperationException("Window did not render");
            var screenshot = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight),
                96, 96, PixelFormats.Pbgra32);
            screenshot.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(screenshot));
            using var file = File.Create(Path.Combine(args[0], name + ".png"));
            encoder.Save(file);
        }
    }

    private static void Paint() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
}
