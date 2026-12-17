using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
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
        if (args is ["--empty-runner-seed"])
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriveBench");
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
                Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
                Directory.Exists(root)) throw new InvalidOperationException("Disposable empty GitHub runner required");
            using var store = TrustedDeviceStore.OpenUserStore();
            var keep = PersistentTrustChecks.Seed(store, "RMX3370");
            for (int i = 1; i < 20; ++i) PersistentTrustChecks.Seed(store, "RMX3370");
            if (!store.RenamePhone(store.Revision, keep.Id, "Keep this phone") ||
                TrustedDeviceStore.ReadUserPhones().Length != 20) throw new InvalidOperationException("Seed failed");
            ReceiverPreferences? persisted = null;
            new ReceiverPreferences(ReceiverTheme.System, new(true, "missing-test-usb", null, true)).SaveIfChanged(ref persisted);
            return;
        }
        if (args is ["--inspect-retained"])
        {
            if (TrustedDeviceStore.ReadUserPhones() is not [{ Nickname: "Keep this phone" }])
                throw new InvalidOperationException("Wrong retained credentials");
            return;
        }
        if (args is ["--lifecycle-sample", var sampleHost, var sampleDirectory]) { LifecycleSample.Run(sampleHost, sampleDirectory); return; }
        if (args is ["--drive", var host, var results]) { ReceiverUiWorkload.Run(host, results); return; }
        if (args is ["--toast-check", var screenshots]) { ReceiverToastChecks.Run(screenshots); return; }
        if (args is ["--saved-workflow", var storePath, var hostPath]) { SavedPhoneWorkflow.Run(storePath, hostPath); return; }
        if (args is ["--preferences"]) { ReceiverPreferenceChecks.Run(); return; }
        if (args is ["--lan-rebind-wpf", var lanHost]) { ReceiverUiCorrections.Run(lanHost, lanRebind: true); return; }
        if (args is ["--lan-selection"]) { ReceiverLanChecks.Run(); return; }
        if (args is ["--startup-faults", var faultHost]) { ReceiverStartupChecks.Run(faultHost); return; }
        if (args is ["--functional", var packagedHost]) { ReceiverUiCorrections.Run(packagedHost); return; }
        if (args is ["--profile-connection", var profileHost, var profileDirectory])
        {
            ReceiverUiCorrections.Run(profileHost, profileDirectory);
            return;
        }
        if (args is ["--find-network", var network]) { FindNetwork(network); return; }
        if (args.Length != 1) throw new ArgumentException("Provide the native screenshot directory.");

        var output = args[0];
        Directory.CreateDirectory(output);
        using var display = ReferenceDisplay.Prepare();
        var app = new Application();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/DriveBench.Receiver;component/Themes/Controls.xaml", UriKind.Relative)
        });
        var window = new MainWindow(new(null, null, null), loadConnection: false);
        foreach (var name in new[] { "PairPanel", "TrustedPanel", "HelpPanel", "SettingsPanel" })
            if (window.FindName(name) is not ContentPresenter { Content: null })
                throw new InvalidOperationException($"{name} was built before first use.");
        window.Show();
        Paint();
        VerifyWindowCommands(window);
        window.Width = 1280;
        window.Height = 820;
        window.Left = window.Top = 0;
        var geometry = new Dictionary<string, object>();
        var failures = new List<string>();

        var lan = new ReceiverAdapter("engineering-lan", IPAddress.Parse("192.168.137.1"), "PC hotspot", null);
        var usbAddress = IPAddress.Parse("192.168.42.2");
        var usb = new ReceiverAdapter("engineering-usb", usbAddress, "USB tethering",
            new UsbReceiverBinding("engineering-usb", "Ethernet 7", 7, usbAddress, 24));
        var changedUsb = usb with { Address = IPAddress.Parse("fe80::3%9"),
            Usb = new UsbReceiverBinding(usb.Id, usb.Name, 9, IPAddress.Parse("fe80::3%9"), 64) };
        var rememberedUsb = new RememberedConnection(true, usb.Id, null, true);
        if (ReceiverAdapter.SelectRemembered([changedUsb, lan], rememberedUsb) != changedUsb ||
            ReceiverAdapter.SelectRemembered([changedUsb with { Id = "other" }, lan], rememberedUsb) != null)
            throw new InvalidOperationException("Remembered USB address/index selection accepted an unrelated interface.");
        var neutral = new ReceiverView("", false, false, true, 0, 0, 0, 0, false);
        var active = new ReceiverView("", true, true, true, 1, 0, 0, 0, false) { PhoneName = "Controller phone" };
        var mixed = new ObservedController(0, 0, 107, 5898, 0, 0, 0, 0);
        var current = new HostStatus(100, 1, 1, new PadReport(5898, 0, 107), LeaseState.Armed, true, false);

        foreach (var theme in new[] { ReceiverTheme.Dark, ReceiverTheme.Light })
        {
            var prefix = theme.ToString().ToLowerInvariant() + "-";
            ReceiverAppearance.Apply(app.Resources, theme);
            window.Width = 1280;
            window.Height = 820;
            Setup(lan, false);
            Set("StatusBadgeText", "Controller ready");
            Set("SetupOutput", "Output verified");
            Set("ConnectionFooter", "Waiting for a phone");
            Invoke("ApplyStatusTone", StatusTone.Good);
            Capture(prefix + "ready");
            AssertReferenceGeometry();
            SetField("_adapterChoices", new[] { lan, lan with { Name = "Home network" } });
            CaptureApplicationDialog(prefix + "dialog-adapter", "OnShowAdapters");
            Setup(null, false, lan, lan with { Name = "Home network" });
            Capture(prefix + "adapter-choice");
            Setup(null, false);
            Capture(prefix + "no-network");
            Setup(null, true);
            Capture(prefix + "usb-waiting");
            SetField("_usbLinkPresent", true);
            Invoke("UpdateSetup", false, null, OutputReadback.Unavailable);
            Capture(prefix + "usb-address");
            Setup(usb, true);
            Capture(prefix + "usb-ready");
            SetField("_boundAdapter", usb);
            Present(neutral, usbLost: true);
            Capture(prefix + "usb-disconnected");
            Setup(lan, false);
            SetField("_explicitlyStopped", true);
            Invoke("UpdateSetup", false, null, OutputReadback.Unavailable);
            Capture(prefix + "stopped");
            SetField("_explicitlyStopped", false);

            SetField("_boundAdapter", lan);
            Present(active);
            Set("Details", "Wi-Fi / LAN · Gaming PC");
            Set("ConnectionFooter", "Paired to Gaming PC");
            Invoke("PresentControls", mixed, null);
            Invoke("PresentControls", null, current);
            if (!Find<TextBlock>("PreviewSource").Text.Contains("Last submitted report"))
                throw new InvalidOperationException("Identical controls hid a verification change.");
            Invoke("PresentControls", null, null);
            Invoke("PresentControls", mixed, null);
            if (Find<TextBlock>("PreviewSource").Text != "Observed controller output" ||
                Find<FrameworkElement>("PreviewValues").Visibility != Visibility.Visible)
                throw new InvalidOperationException("Preview did not restore identical observed controls.");
            Capture(prefix + "active");
            CaptureApplicationDialog(prefix + "dialog-details", "OnConnectionDetails");
            Invoke("PresentControls", mixed with { Buttons = 0x0010 }, null);
            if (Find<TextBlock>("MenuState").Text != "Menu pressed")
                throw new InvalidOperationException("Observed Xbox Menu state was not presented.");
            Present(active with { Armed = false, WaitingForNeutralProof = true });
            Invoke("PresentControls", new ObservedController(), null);
            Capture(prefix + "neutral");
            Present(active with { Armed = false, Recovering = true });
            Invoke("PresentControls", new ObservedController(), null);
            Capture(prefix + "input-interrupted");
            Present(active with { Armed = false }, available: false);
            Capture(prefix + "controller-unavailable");
            Present(active with { Armed = false }, available: false, restoring: true);
            Capture(prefix + "recovering");
            Present(active, OutputReadback.VerificationUnavailable);
            Invoke("PresentControls", null, current);
            if (!Find<TextBlock>("PreviewSource").Text.Contains("Last submitted report"))
                throw new InvalidOperationException("The unverified readout lacks its actual source.");
            Capture(prefix + "verification-unavailable");
            Present(active, OutputReadback.PersistentMismatch);
            Invoke("PresentControls", null, current);
            Capture(prefix + "mismatch");

            Pairing();
            Capture(prefix + "pairing");
            Find<Border>("QrFrame").Visibility = Visibility.Collapsed;
            Find<Border>("ExpiredCode").Visibility = Visibility.Visible;
            Find<Button>("CopyButton").Visibility = Visibility.Collapsed;
            Find<Button>("RegenerateButton").Visibility = Visibility.Visible;
            Set("PairTitle", "Your pairing code expired");
            Set("QrCaption", "This code is no longer valid");
            Capture(prefix + "pairing-expired");
            Page("SettingsPanel");
            Find<RadioButton>(theme + "Theme").IsChecked = true;
            ReceiverAppearance.Apply(app.Resources, theme);
            Capture(prefix + "settings");
            Page("TrustedPanel");
            Find<ItemsControl>("TrustedPhones").ItemsSource = new[] { new PhoneFixture("Controller phone", true) };
            Find<Border>("EmptyPhones").Visibility = Visibility.Collapsed;
            Find<Button>("SavedPairButton").Visibility = Visibility.Visible;
            Capture(prefix + "saved");
            Find<ItemsControl>("TrustedPhones").ItemsSource = null;
            Find<Border>("EmptyPhones").Visibility = Visibility.Visible;
            Find<Button>("SavedPairButton").Visibility = Visibility.Collapsed;
            Capture(prefix + "saved-empty");
            Page("HelpPanel");
            Present(active);
            Capture(prefix + "diagnostics");
            CaptureApplicationDialog(prefix + "diagnostics-details", "OnBuildDetails");
            window.ShowToast(MainWindow.ToastTone.Error, "Receiver couldn’t listen", "Check the cable and try again.");
            Setup(null, true);
            Set("Status", "Couldn’t prepare Receiver");
            Set("StatusHint", "Check the selected connection and try again.");
            Capture(prefix + "preparation-error");
            window.DismissToast();
            CaptureDialog(prefix + "dialog-recording", "Restart to record timing?", "The Receiver restarts to enable compact timing. Controls are released and the phone disconnects. Reconnect from DriveBench on your phone when the Receiver is ready.", "Restart and record");
            CaptureDialog(prefix + "dialog-forget", "Forget this phone?", "This phone will need to scan a new pairing code before it can reconnect.", "Forget phone", true);
            CaptureDialog(prefix + "dialog-forget-all", "Forget all saved phones?", "Each phone will need to scan a new pairing code. This PC’s pairing identity is kept.", "Forget all phones", true);
            CaptureDialog(prefix + "dialog-renew", "Renew pairing identity?", "This replaces the Receiver’s pairing identity and removes all saved phones. Every phone will need to pair again.", "Renew identity", true);
            CaptureDialog(prefix + "dialog-stop", "Stop the receiver?", "The phone will disconnect and controls will be released. Saved pairing is kept.", "Stop receiver", true);
            CaptureDialog(prefix + "dialog-disconnect", "Disconnect your phone?", "Controls will be released. Your phone stays saved, so you can reconnect without pairing again.", "Disconnect", true);
        }

        window.Width = 1040;
        window.Height = 720;
        Setup(lan, false);
        Capture("light-standard-connection");
        Pairing();
        Capture("light-standard-pairing");
        Page("SettingsPanel");
        Capture("light-standard-settings");
        Page("HelpPanel");
        Capture("light-standard-diagnostics");
        window.Width = 1280;
        window.Height = 820;
        ReceiverAppearance.Apply(app.Resources, ReceiverTheme.System, highContrast: true);
        Setup(lan, false);
        Capture("high-contrast-ready");
        ReceiverAppearance.Apply(app.Resources, ReceiverTheme.Dark, scale: 200);
        window.MinWidth = 440;
        window.MinHeight = 320;
        window.Width = 600;
        window.Height = 460;
        Pairing();
        Capture("enlarged-text-pairing");
        Find<ScrollViewer>("Workspace").ScrollToBottom();
        Capture("enlarged-text-pairing-bottom");
        if (Find<ScrollViewer>("Workspace").VerticalOffset <= 0 || !Find<Button>("CopyButton").IsVisible)
            throw new InvalidOperationException("Enlarged text on a constrained window lost access to the workspace scroll path.");
        File.WriteAllText(Path.Combine(output, "native-geometry.json"), JsonSerializer.Serialize(geometry, new JsonSerializerOptions { WriteIndented = true }));
        window.Close();
        if (failures.Count > 0) throw new InvalidOperationException(string.Join(" | ", failures));

        T Find<T>(string name) where T : class => (T)window.FindName(name);
        void Set(string name, string value) => Find<TextBlock>(name).Text = value;
        void SetField(string name, object? value) =>
            typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);
        void Invoke(string name, params object?[] values) =>
            typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, values);
        void Page(string name)
        {
            var page = Find<FrameworkElement>(name);
            object? prior = (page as ContentPresenter)?.Content;
            Invoke("ShowPage", page);
            if (page is ContentPresenter presenter &&
                (presenter.Content == null || prior != null && !ReferenceEquals(prior, presenter.Content)))
                throw new InvalidOperationException($"{name} did not realize and retain its content.");
        }
        void Setup(ReceiverAdapter? adapter, bool chooseUsb, params ReceiverAdapter[] alternatives)
        {
            SetField("_boundAdapter", null);
            Find<RadioButton>(chooseUsb && (adapter == null || adapter.Usb != null) ? "UsbChoice" : "LocalChoice").IsChecked = true;
            SetField("_scanned", true);
            SetField("_usbLinkPresent", false);
            Invoke("SetAdapterChoices", alternatives.Length > 0 ? alternatives : adapter == null ? Array.Empty<ReceiverAdapter>() : new[] { adapter }, adapter);
            Page("ConnectionPanel");
            Find<StackPanel>("SetupPanel").Visibility = Visibility.Visible;
            Find<StackPanel>("SessionPanel").Visibility = Visibility.Collapsed;
        }
        void Present(ReceiverView view, OutputReadback readback = OutputReadback.Matches, bool available = true, bool restoring = false, bool usbLost = false)
        {
            var state = ReceiverPresentation.From(view, new(available, available && !view.Armed, ""), readback,
                false, restoring, usbLost);
            Invoke("ApplyPresentation", state, view, readback);
            // Controlled visual states have no real Host. Hold their injected sample for the capture.
            var timer = (DispatcherTimer)typeof(MainWindow).GetField("_previewTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            if (Find<StackPanel>("SessionPanel").IsVisible && !timer.IsEnabled)
                throw new InvalidOperationException("Visible controls did not schedule a preview update.");
            timer.Stop();
        }
        void Pairing()
        {
            Page("PairPanel");
            using var data = QRCodeGenerator.GenerateQrCode("DRIVEBENCH DESIGN PREVIEW ONLY. This is not a pairing invitation.", QRCodeGenerator.ECCLevel.M);
            using var code = new PngByteQRCode(data);
            using var bytes = new MemoryStream(code.GetGraphic(6));
            var bitmap = new BitmapImage();
            bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.StreamSource = bytes; bitmap.EndInit();
            Find<Image>("PairQr").Source = bitmap;
            Find<Border>("QrFrame").Visibility = Visibility.Visible;
            Find<Border>("ExpiredCode").Visibility = Visibility.Collapsed;
            Find<Button>("CopyButton").Visibility = Visibility.Visible;
            Find<Button>("RegenerateButton").Visibility = Visibility.Collapsed;
            Set("PairTitle", "Let’s connect your phone");
            Set("PairComputer", "Gaming PC");
            Set("PairAdapter", "PC hotspot");
            Set("QrCaption", "Expires in 59s");
        }
        void AssertReferenceGeometry()
        {
            var rail = Find<Border>("Rail");
            var title = Find<TextBlock>("Status");
            var choice = Find<RadioButton>("LocalChoice");
            if (Math.Abs(window.ActualWidth - 1280) > 2 || Math.Abs(window.ActualHeight - 820) > 2 ||
                Math.Abs(rail.ActualWidth - 240) > 2 || Math.Abs(title.TranslatePoint(default, window).X - 272) > 3 ||
                title.FontSize != 28 || Math.Abs(choice.ActualHeight - 96) > 3)
                failures.Add($"Reference desktop width={window.ActualWidth} height={window.ActualHeight} rail={rail.ActualWidth} titleLeft={title.TranslatePoint(default, window).X} titleSize={title.FontSize} transportHeight={choice.ActualHeight}.");
            var typeface = new Typeface(title.FontFamily, title.FontStyle, title.FontWeight, title.FontStretch);
            if (typeface.TryGetGlyphTypeface(out var glyphs))
                Console.WriteLine($"Reference heading uses {string.Join(", ", glyphs.FamilyNames.Values)} ({glyphs.FontUri}).");
            if (new RadioButtonAutomationPeer(choice).GetName() != "Wi-Fi / LAN" || choice.IsChecked != true)
                throw new InvalidOperationException("The transport selection is not exposed to accessibility.");
        }
        void Capture(string name)
        {
            Paint();
            NativeCapture.Save(window, Path.Combine(output, name + ".png"));
            if ((name.StartsWith("dark-") || name.StartsWith("light-")) &&
                Find<ScrollViewer>("Workspace").ScrollableHeight > 1)
                failures.Add($"{name} needs {Find<ScrollViewer>("Workspace").ScrollableHeight:F1} DIP of vertical scrolling.");
            geometry[name] = new[] { "Caption", "Rail", "Workspace", "Status", "StatusHint", "TransportPicker", "LocalChoice", "ConnectionCardGrid",
                "SessionPanel", "ConnectedStrip", "PreviewCard", "OutputWarning", "PreviewValues", "PairLayout", "SettingsPanel", "TrustedPanel", "HelpPanel" }
                .Select(Find<FrameworkElement>).Where(item => item?.IsVisible == true)
                .ToDictionary(item => item.Name, item =>
                {
                    var position = item.TranslatePoint(default, window);
                    return new[] { position.X, position.Y, item.ActualWidth, item.ActualHeight };
                });
        }

        void CaptureApplicationDialog(string name, string handler)
        {
            if (handler == "OnBuildDetails")
                ((Task<string>)typeof(MainWindow).GetMethod("GetBuildDetailsAsync",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!).GetAwaiter().GetResult();
            var capture = Dispatcher.CurrentDispatcher.InvokeAsync(() =>
            {
                var dialog = app.Windows.OfType<ReceiverConfirmation>().Single();
                try { NativeCapture.Save(dialog, Path.Combine(output, name + ".png")); }
                finally { dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Invoke(handler, window, new RoutedEventArgs());
            capture.Wait();
        }

        void CaptureDialog(string name, string title, string detail, string action, bool destructive = false)
        {
            var dialog = new ReceiverConfirmation(window, title, detail, action, destructive);
            dialog.Loaded += (_, _) => Dispatcher.CurrentDispatcher.InvokeAsync(() =>
            {
                try
                {
                    if (dialog.FindName("Cancel") is not Button { IsKeyboardFocused: true })
                        throw new InvalidOperationException("Confirmation did not focus Cancel.");
                    NativeCapture.Save(dialog, Path.Combine(output, name + ".png"));
                }
                finally { dialog.Close(); }
            });
            dialog.ShowDialog();
        }
    }

    private sealed record PhoneFixture(string Name, bool CanEdit);

    private static void VerifyWindowCommands(Window window)
    {
        const int windowStyle = -16, maximizeBox = 0x00010000, sizeBox = 0x00040000, systemMenu = 0x00080000;
        const int systemCommand = 0x0112, maximize = 0xf030, minimize = 0xf020, restore = 0xf120;
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        int style = GetWindowLong(hwnd, windowStyle);
        if ((style & (maximizeBox | sizeBox)) != 0 || (style & systemMenu) == 0)
            throw new InvalidOperationException("The window must keep its system menu with maximize and resize disabled.");
        SendMessage(hwnd, 0x00a3, 2, IntPtr.Zero); // WM_NCLBUTTONDBLCLK on HTCAPTION
        Paint();
        if (window.WindowState != WindowState.Normal) throw new InvalidOperationException("Caption double-click maximized the window.");
        foreach (var (command, state) in new[] { (maximize, WindowState.Normal), (restore, WindowState.Normal),
            (minimize, WindowState.Minimized), (restore, WindowState.Normal) })
        {
            SendMessage(hwnd, systemCommand, command, IntPtr.Zero);
            Paint();
            if (window.WindowState != state) throw new InvalidOperationException($"Expected native state {state}.");
        }
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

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
            if (!ReceiverAdapter.IsCurrent(adapter) ||
                ReceiverAdapter.IsCurrent(adapter with { Address = System.Net.IPAddress.Loopback }) ||
                ReceiverAdapter.IsCurrent(adapter with { Id = Guid.NewGuid().ToString("B") }))
                throw new InvalidOperationException("The selected binding check disagreed with the adapter snapshot.");
            File.WriteAllText(path, JsonSerializer.Serialize(new { AdapterId = adapter.Id, Address = adapter.Address.ToString(), NetworkId = network }));
            Console.WriteLine("PASS: queried and revalidated the same Windows network identifier via typed NLM interop.");
            return;
        }
        throw new InvalidOperationException($"No local IPv4 adapter had an unambiguous Windows network identity ({candidates.Length} address candidates).");
    }
}
