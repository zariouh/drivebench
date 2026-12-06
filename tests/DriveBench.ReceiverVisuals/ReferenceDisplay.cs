using System.Runtime.InteropServices;

internal sealed class ReferenceDisplay : IDisposable
{
    private readonly DisplayMode _original;
    private readonly bool _changed;

    private ReferenceDisplay(DisplayMode original, bool changed) => (_original, _changed) = (original, changed);

    public static ReferenceDisplay Prepare()
    {
        // Leave room for the taskbar and the application frame. This changes the
        // active lab display only and never saves settings to the registry.
        var original = new DisplayMode();
        if (!ReadMode(-1, ref original))
        {
            Console.WriteLine("Could not read the Windows runner display mode.");
            return new ReferenceDisplay(original, false);
        }

        Console.WriteLine($"Original Windows display: {original.Width}x{original.Height}.");
        if (Fits(original)) return new ReferenceDisplay(original, false);

        var available = new List<DisplayMode>();
        for (int index = 0; ; index++)
        {
            var mode = new DisplayMode();
            if (!ReadMode(index, ref mode)) break;
            if (Fits(mode) && mode.BitsPerPixel == original.BitsPerPixel) available.Add(mode);
        }

        foreach (var mode in available.OrderBy(mode => mode.Width * mode.Height))
        {
            var candidate = mode;
            int result = ChangeDisplaySettings(ref candidate, 0);
            Console.WriteLine($"Request Windows display {mode.Width}x{mode.Height}: {result}.");
            if (result == 0) return new ReferenceDisplay(original, true);
        }

        Console.WriteLine("No usable Windows display mode is available for the full reference capture.");
        return new ReferenceDisplay(original, false);
    }

    private static bool Fits(DisplayMode mode) => mode.Width >= 1280 && mode.Height >= 880;

    private static bool ReadMode(int index, ref DisplayMode mode)
    {
        mode.Size = (ushort)Marshal.SizeOf<DisplayMode>();
        return EnumDisplaySettings(null, index, ref mode);
    }

    public void Dispose()
    {
        if (!_changed) return;
        var mode = _original;
        int result = ChangeDisplaySettings(ref mode, 0);
        if (result != 0) Console.WriteLine($"Restoring the Windows runner display returned {result}.");
    }

    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct DisplayMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(168)] public uint BitsPerPixel;
        [FieldOffset(172)] public uint Width;
        [FieldOffset(176)] public uint Height;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, EntryPoint = "EnumDisplaySettingsW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettings(string? deviceName, int mode, ref DisplayMode devMode);

    [DllImport("user32.dll", ExactSpelling = true, EntryPoint = "ChangeDisplaySettingsW")]
    private static extern int ChangeDisplaySettings(ref DisplayMode devMode, int flags);
}
