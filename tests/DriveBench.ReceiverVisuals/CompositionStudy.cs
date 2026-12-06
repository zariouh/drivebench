using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using DriveBench.Receiver;
using QRCoder;

internal static class CompositionStudy
{
    internal static void Render(string directory)
    {
        Directory.CreateDirectory(directory);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/DriveBench.Receiver;component/Themes/Controls.xaml", UriKind.Relative)
        });
        foreach (var (name, width, height, horizontal) in new[]
        {
            ("landscape", 636, 414, true), ("near-square", 560, 472, true), ("portrait", 452, 600, false)
        })
        {
            ReceiverAppearance.Apply(app.Resources, ReceiverTheme.Dark);
            using var qr = QRCodeGenerator.GenerateQrCode("DriveBench engineering layout sample", QRCodeGenerator.ECCLevel.Q);
            using var png = new PngByteQRCode(qr);
            var image = new BitmapImage();
            using var stream = new MemoryStream(png.GetGraphic(5));
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            var setup = Page("Connect your phone", "Choose how your phone connects to this PC.",
                Row(Choice("Local network", true), Choice("Direct USB")),
                Paragraph("Connect both devices to the same network."),
                Row(Action("Pair a phone", "PrimaryButton"), Action("Check again", "QuietButton")));
            var pairDetails = Page("Pair a phone", "On Android, open DriveBench and tap Connect. Choose this connection and scan the code.",
                Action("Copy pairing text"), Paragraph("Expires in 0:54"));
            var scan = new Image { Source = image, Width = horizontal ? 150 : 166, Height = horizontal ? 150 : 166, HorizontalAlignment = HorizontalAlignment.Left };
            FrameworkElement pairing = horizontal ? SideBySide(pairDetails, scan) : Page("Pair a phone", "Open Connect on your phone and scan this code.", scan, Row(Action("Copy pairing text"), Paragraph("Expires in 0:54")));
            var phone = Page("Phone", "Controller phone · Connected");
            var controller = Page("Controller", "Windows output verified");
            FrameworkElement facts = horizontal ? SideBySide(phone, controller) : new StackPanel { Children = { phone, controller } };
            var active = Page("Controls active", "Select the Xbox controller in your game if needed.",
                facts, Action("Check controls", "QuietButton"));
            var preview = Page("Check controls", "Observed Windows controller output",
                Gauge("Steering · 18% left", -18, true), Gauge("Throttle · 49%", 49), Gauge("Brake · 13%", 13));
            var settings = Page("Settings", "Appearance",
                Row(Choice("System", true), Choice("Dark"), Choice("Light")),
                Paragraph("Connection and controller"),
                Row(Action("Connection settings"), Action("Saved phones"), Action("Stop Receiver", "QuietButton")));
            foreach (var (state, panel) in new[] { ("setup", (FrameworkElement)setup), ("pair", pairing), ("active", active), ("preview", preview), ("settings", settings) })
                Capture(directory, $"{name}-{state}", width, height, panel, Row(Action("Back", "QuietButton"), Action("Help", "QuietButton")));
        }
        foreach (var (theme, scale) in new[] { (ReceiverTheme.Dark, 100), (ReceiverTheme.Light, 100), (ReceiverTheme.Dark, 150) })
        {
            ReceiverAppearance.Apply(app.Resources, theme, scale: scale);
            var disabled = Action("Unavailable"); disabled.IsEnabled = false;
            var picker = new ComboBox { ItemsSource = new[] { "Windows default", "Dark", "Light" }, SelectedIndex = 0 };
            var gallery = Page("Receiver components", "Supporting information on the application surface.",
                Row(Action("Pair a phone", "PrimaryButton"), Action("Disconnect"), Action("Help", "QuietButton")),
                Row(Action("Forget phone", "DestructiveButton"), disabled),
                Row(Choice("Local network", true), Choice("Direct USB"), picker),
                Row(Status("Output verified", "ActiveGlyph", "GoodBrush"), Status("Recovering", "WarningGlyph", "WarningBrush"),
                    Status("Unavailable", "FailureGlyph", "ErrorBrush")),
                Action("Check controls", "NavigationButton"),
                Gauge("Steering · center", 0, true));
            Capture(directory, $"gallery-{theme.ToString().ToLowerInvariant()}-{scale}", 690, 490, gallery, Row(Action("Back", "QuietButton")));
        }
        app.Shutdown();
    }

    private static void Capture(string directory, string name, int width, int height, FrameworkElement page, FrameworkElement footer)
    {
        var caption = new ReceiverCaption();
        var root = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(caption, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        footer.Margin = (Thickness)Application.Current.FindResource("FooterInset");
        root.Children.Add(caption);
        root.Children.Add(footer);
        root.Children.Add(new Border
        {
            MaxWidth = (double)Application.Current.FindResource("ContentMeasure"),
            Padding = (Thickness)Application.Current.FindResource("PageInset"),
            VerticalAlignment = VerticalAlignment.Center,
            Child = page
        });
        var window = new Window
        {
            Title = "DriveBench", Width = width, Height = height, ResizeMode = ResizeMode.CanMinimize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, UseLayoutRounding = true,
            Content = root
        };
        window.SetResourceReference(Window.BackgroundProperty, "WindowBrush");
        window.SetResourceReference(Window.ForegroundProperty, "TextBrush");
        window.SetResourceReference(Window.FontFamilyProperty, "InterfaceFont");
        window.SetResourceReference(Window.FontSizeProperty, "BodySize");
        WindowChrome.SetWindowChrome(window, new WindowChrome { CaptionHeight = 40, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(0) });
        ReceiverCaption.Attach(window);
        window.Show();
        NativeCapture.Save(window, Path.Combine(directory, $"study-{name}.png"));
        window.Close();
    }

    private static StackPanel Page(string title, string detail, params FrameworkElement[] children)
    {
        var panel = new StackPanel();
        panel.Children.Add(Text(title, "SectionTitle"));
        panel.Children.Add(Paragraph(detail));
        foreach (var child in children)
        {
            child.Margin = (Thickness)Application.Current.FindResource("ItemTop");
            panel.Children.Add(child);
        }
        return panel;
    }

    private static StackPanel Gauge(string label, int value, bool steering = false)
    {
        var meter = new ProgressBar { Height = 12, Minimum = steering ? -100 : 0, Maximum = 100, Value = value };
        if (steering) meter.SetResourceReference(FrameworkElement.StyleProperty, "SteeringPosition");
        return new StackPanel { Children = { Text(label, "StatusValue"), meter } };
    }

    private static WrapPanel Row(params UIElement[] children)
    {
        var panel = new WrapPanel();
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    private static Panel SideBySide(FrameworkElement first, FrameworkElement second)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 145 });
        grid.Children.Add(first);
        Grid.SetColumn(second, 2);
        grid.Children.Add(second);
        return grid;
    }

    private static Button Action(string label, string? style = null)
    {
        var button = new Button { Content = label };
        if (style != null) button.SetResourceReference(FrameworkElement.StyleProperty, style);
        return button;
    }

    private static RadioButton Choice(string label, bool selected = false)
    {
        var choice = new RadioButton { Content = label, IsChecked = selected, Margin = new Thickness(0, 0, 6, 4) };
        choice.SetResourceReference(FrameworkElement.StyleProperty, "TransportOption");
        return choice;
    }

    private static UIElement Status(string label, string glyph, string brush)
    {
        var text = Paragraph(label);
        text.Margin = new Thickness(6, 0, 16, 0);
        var icon = new System.Windows.Shapes.Path { Data = (Geometry)Application.Current.FindResource(glyph) };
        icon.SetResourceReference(FrameworkElement.StyleProperty, "LineIcon");
        icon.SetResourceReference(System.Windows.Shapes.Path.StrokeProperty, brush);
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, text } };
    }

    private static TextBlock Paragraph(string value) => Text(value, "Instruction");

    private static TextBlock Text(string value, string style)
    {
        var label = new TextBlock { Text = value };
        label.SetResourceReference(FrameworkElement.StyleProperty, style);
        return label;
    }
}
