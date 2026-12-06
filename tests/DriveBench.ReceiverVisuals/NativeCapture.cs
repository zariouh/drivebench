using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static class NativeCapture
{
    internal static void Save(Window window, string file)
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        SaveHandle(new WindowInteropHelper(window).Handle, file);
    }

    internal static void SavePopup(FrameworkElement item, string file)
    {
        var source = PresentationSource.FromVisual(item) as HwndSource
            ?? throw new InvalidOperationException("The WPF item is not in an open native popup.");
        SaveHandle(source.Handle, file);
    }

    private static void SaveHandle(IntPtr hwnd, string file)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            // PrintWindow can return the preceding compositor frame after a synchronous page change.
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(55) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
            _ = DwmFlush();
            if (TrySave(hwnd, file)) return;
        }
        throw new InvalidOperationException($"Windows returned a blank capture for {file}.");
    }

    private static bool TrySave(IntPtr hwnd, string file)
    {
        if (!GetWindowRect(hwnd, out var rect))
            throw new InvalidOperationException("The WPF test did not create a native window.");
        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
        var dc = GetDC(hwnd);
        if (dc == IntPtr.Zero) throw new InvalidOperationException("Windows could not supply a window device context.");
        try
        {
            var memory = CreateCompatibleDC(dc);
            var bitmap = CreateCompatibleBitmap(dc, width, height);
            IntPtr previous = IntPtr.Zero;
            try
            {
                if (memory == IntPtr.Zero || bitmap == IntPtr.Zero)
                    throw new InvalidOperationException("Windows could not allocate a capture bitmap.");
                previous = SelectObject(memory, bitmap);
                if (!PrintWindow(hwnd, memory, 2))
                    throw new InvalidOperationException("Windows could not capture the full WPF window.");
                var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                var pixels = new byte[width * height * 4];
                var readable = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
                readable.CopyPixels(pixels, width * 4, 0);
                var colors = new HashSet<int>();
                for (int offset = 0; offset < pixels.Length && colors.Count < 8; offset += 4)
                    colors.Add(pixels[offset] | pixels[offset + 1] << 8 | pixels[offset + 2] << 16);
                if (colors.Count < 8) return false;
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(image));
                using var output = File.Create(file);
                png.Save(output);
                return true;
            }
            finally
            {
                if (previous != IntPtr.Zero) SelectObject(memory, previous);
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                if (memory != IntPtr.Zero) DeleteDC(memory);
            }
        }
        finally { ReleaseDC(hwnd, dc); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr bitmap);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr bitmap);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
}
