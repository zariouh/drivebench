using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Threading;
using DriveBench.Receiver;

internal static class GalleryInteraction
{
    internal static void Capture(string directory)
    {
        Directory.CreateDirectory(directory);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/DriveBench.Receiver;component/Themes/Controls.xaml", UriKind.Relative)
        });
        foreach (var theme in new[] { ReceiverTheme.Dark, ReceiverTheme.Light })
        {
            ReceiverAppearance.Apply(app.Resources, theme);
            var action = new Button { Content = "Pair a phone", HorizontalAlignment = HorizontalAlignment.Left };
            action.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
            var caption = new ReceiverCaption();
            DockPanel.SetDock(caption, Dock.Top);
            var title = new TextBlock { Text = "Primary action" };
            title.SetResourceReference(FrameworkElement.StyleProperty, "SectionTitle");
            var root = new DockPanel
            {
                Children = { caption, new StackPanel { Margin = new Thickness(24), Children = { title, action } } }
            };
            var window = new Window { Title = "DriveBench", Width = 390, Height = 208,
                WindowStartupLocation = WindowStartupLocation.CenterScreen, ResizeMode = ResizeMode.CanMinimize, Content = root };
            window.SetResourceReference(Window.BackgroundProperty, "WindowBrush");
            window.SetResourceReference(Window.FontFamilyProperty, "InterfaceFont");
            window.SetResourceReference(Window.FontSizeProperty, "BodySize");
            WindowChrome.SetWindowChrome(window, new WindowChrome { CaptionHeight = 40, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(0) });
            ReceiverCaption.Attach(window);
            window.Show();
            window.Activate();
            WaitForInput();
            var hwnd = new WindowInteropHelper(window).Handle;
            string prefix = theme.ToString().ToLowerInvariant();
            NativeCapture.Save(window, Path.Combine(directory, prefix + "-normal.png"));
            var oldPosition = new NativePoint();
            if (GetCursorPos(out oldPosition) && GetForegroundWindow() == hwnd)
            {
                var center = action.PointToScreen(new Point(action.ActualWidth / 2, action.ActualHeight / 2));
                try
                {
                    var position = new NativePoint { X = (int)center.X, Y = (int)center.Y };
                    if (WindowFromPoint(position) == hwnd && SetCursorPos(position.X, position.Y))
                    {
                        WaitForInput();
                        if (action.IsMouseOver)
                        {
                            NativeCapture.Save(window, Path.Combine(directory, prefix + "-hover.png"));
                            Console.WriteLine($"PASS {theme}: actual WPF hover");
                            if (GetForegroundWindow() == hwnd && WindowFromPoint(position) == hwnd)
                            {
                                mouse_event(2, 0, 0, 0, UIntPtr.Zero);
                                try
                                {
                                    WaitForInput();
                                    if (action.IsPressed)
                                    {
                                        NativeCapture.Save(window, Path.Combine(directory, prefix + "-pressed.png"));
                                        Console.WriteLine($"PASS {theme}: actual WPF press");
                                    }
                                }
                                finally { mouse_event(4, 0, 0, 0, UIntPtr.Zero); }
                            }
                        }
                    }
                }
                finally { SetCursorPos(oldPosition.X, oldPosition.Y); }
            }
            Keyboard.Focus(action);
            WaitForInput();
            if (action.IsKeyboardFocused)
            {
                NativeCapture.Save(window, Path.Combine(directory, prefix + "-focused.png"));
                Console.WriteLine($"PASS {theme}: WPF keyboard focus");
            }
            window.Close();
        }
        app.Shutdown();
    }

    private static void WaitForInput()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(85) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);
}
