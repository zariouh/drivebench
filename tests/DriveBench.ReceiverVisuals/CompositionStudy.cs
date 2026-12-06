using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DriveBench.Receiver;

internal static class CompositionStudy
{
    public static void Render(string destination)
    {
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/DriveBench.Receiver;component/Themes/Controls.xaml", UriKind.Relative)
        });
        ReceiverAppearance.Apply(application.Resources, ReceiverTheme.Dark, scale: 100);
        foreach (var (name, value) in new[] { ("Window", "#101820"), ("Chrome", "#101820"), ("Surface", "#16232D"), ("Control", "#1C2C37"), ("Text", "#EDF3F7"), ("Muted", "#B0BCC8"), ("Divider", "#2C3C48"), ("Accent", "#87DCC3"), ("Good", "#87DCC3") })
            application.Resources[name + "Brush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        Directory.CreateDirectory(destination);
        Save("study-01-open", 736, 480, 0);
        Save("study-02-lightly-grouped", 760, 500, 1);
        Save("study-03-connection-column", 800, 520, 2);
        application.Shutdown();

        void Save(string name, int width, int height, int layout)
        {
            var frame = new DockPanel { Background = BrushFor("Window"), Margin = new Thickness(28, 16, 28, 14) };
            var chrome = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 22) };
            chrome.Children.Add(Text("DriveBench", 20, weight: FontWeights.SemiBold));
            chrome.Children.Add(Text("Receiver", 12, "Muted", new Thickness(12, 5, 0, 0)));
            DockPanel.SetDock(chrome, Dock.Top);
            frame.Children.Add(chrome);
            var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = false };
            foreach (string label in new[] { "Settings", "Help & diagnostics", "Disconnect phone" })
            {
                var action = new Button { Content = label };
                DockPanel.SetDock(action, label == "Disconnect phone" ? Dock.Right : Dock.Left);
                footer.Children.Add(action);
            }
            DockPanel.SetDock(footer, Dock.Bottom);
            frame.Children.Add(footer);
            var content = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            var facts = new Grid { Margin = new Thickness(0, 18, 0, 12) };
            var phone = Fact("Phone connection", "Controller phone · Connected");
            var controller = Fact("Virtual Xbox controller", "Controller output verified");
            if (layout == 0)
            {
                facts.ColumnDefinitions.Add(new ColumnDefinition());
                facts.ColumnDefinitions.Add(new ColumnDefinition());
                Grid.SetColumn(controller, 1);
            }
            else
            {
                facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(controller, 1);
            }
            facts.Children.Add(phone);
            facts.Children.Add(controller);
            var transport = Text("Direct USB", 13, "Muted", new Thickness(0, 0, 0, 6));
            var heading = Text("Controls active", 32, "Good", weight: FontWeights.SemiBold);
            var detail = Text("Select the Xbox controller in your game if needed.", 15, "Muted", new Thickness(0, 6, 0, 0));
            var preview = new Expander { Header = "Check controls" };
            if (layout == 0)
            {
                content.Children.Add(heading);
                content.Children.Add(detail);
                content.Children.Add(Divider());
                content.Children.Add(facts);
                content.Children.Add(preview);
                content.Children.Add(Text("Direct USB", 12, "Muted", new Thickness(0, 20, 0, 0)));
            }
            else if (layout == 1)
            {
                var group = new StackPanel();
                foreach (var child in new FrameworkElement[] { transport, heading, detail, facts, preview }) group.Children.Add(child);
                content.Children.Add(new Border { Background = BrushFor("Surface"), Padding = new Thickness(20), CornerRadius = new CornerRadius(8), Child = group });
            }
            else
            {
                var columns = new Grid();
                columns.ColumnDefinitions.Add(new ColumnDefinition());
                columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
                var story = new StackPanel { Margin = new Thickness(0, 0, 20, 0) };
                foreach (var child in new FrameworkElement[] { heading, detail, Divider(), preview }) story.Children.Add(child);
                var rail = new StackPanel();
                rail.Children.Add(transport);
                rail.Children.Add(facts);
                var surface = new Border { Background = BrushFor("Surface"), Padding = new Thickness(16), Child = rail };
                Grid.SetColumn(surface, 1);
                columns.Children.Add(story);
                columns.Children.Add(surface);
                content.Children.Add(columns);
            }
            frame.Children.Add(content);
            var background = new Border { Background = BrushFor("Window"), Child = frame };
            var window = new Window { Width = width, Height = height, Content = background, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), UseLayoutRounding = true };
            window.Show();
            window.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)background.ActualWidth * 2, (int)background.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(background);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.Combine(destination, name + ".png"));
            png.Save(output);
            window.Close();
        }
    }

    private static Brush BrushFor(string name) => (Brush)Application.Current.Resources[name + "Brush"];

    private static TextBlock Text(string text, double size, string color = "Text", Thickness margin = default, FontWeight? weight = null) =>
        new() { Text = text, FontSize = size, Foreground = BrushFor(color), Margin = margin, FontWeight = weight ?? FontWeights.Normal };

    private static Border Divider() => new() { BorderBrush = BrushFor("Divider"), BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 16, 0, 0) };

    private static StackPanel Fact(string title, string value)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 12, 12) };
        panel.Children.Add(Text(title, 13, "Muted"));
        panel.Children.Add(Text(value, 14, margin: new Thickness(0, 4, 0, 0), weight: FontWeights.SemiBold));
        return panel;
    }
}
