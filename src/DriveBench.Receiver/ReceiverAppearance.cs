using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace DriveBench.Receiver;

internal enum ReceiverTheme { System, Dark, Light }

internal static class ReceiverAppearance
{
    private static readonly (string Key, string Dark, string Light)[] Colors =
    [
        ("Window", "#10171F", "#F6F8FA"), ("Nav", "#0E151D", "#EDF2F5"),
        ("Chrome", "#17212B", "#F0F4F6"), ("Surface", "#17222D", "#FFFFFF"),
        ("Control", "#202E3B", "#EEF3F6"), ("Hover", "#263643", "#E7EEF2"),
        ("Pressed", "#24333F", "#D9E0E5"), ("Text", "#EDF3F7", "#17252D"),
        ("Muted", "#A8B6C4", "#526570"), ("Dim", "#899BAB", "#687B87"),
        ("Divider", "#2D3D4B", "#CEDAE0"), ("Outline", "#2D3D4B", "#CEDAE0"),
        ("SoftLine", "#22313D", "#E1E8EC"), ("Accent", "#A4EFD1", "#12664F"),
        ("AccentText", "#09251E", "#FFFFFF"), ("AccentSurface", "#1B3633", "#E0F1E9"),
        ("AccentLine", "#668D80", "#92B6A6"), ("AccentHover", "#ADF1D6", "#2A7561"),
        ("AccentPressed", "#9AE1C4", "#115F4A"), ("Selection", "#192C30", "#F0F8F4"),
        ("NavSelection", "#213735", "#D6E9E1"), ("AppearanceSelection", "#172128", "#EBF1F1"),
        ("Good", "#A4EFD1", "#12664F"), ("Warning", "#EFC28B", "#82551D"),
        ("WarningSurface", "#30291F", "#FFF3DF"), ("WarningLine", "#5E4E3B", "#E1CBB4"),
        ("Error", "#F3A2A6", "#AB3547"), ("DangerSurface", "#38252D", "#FCE7EB"),
        ("Focus", "#A4EFD1", "#12664F"), ("CloseHover", "#BC3846", "#BC3846"),
        ("CloseInk", "#FFFFFF", "#FFFFFF")
    ];

    private static readonly (string Key, double Size)[] Typography =
    [
        ("BodySize", 16), ("BodyLine", 25.6), ("ReadingSize", 17), ("ReadingLine", 27.2),
        ("CaptionSize", 14), ("CaptionLine", 21), ("MetaSize", 13), ("HeadlineSize", 38),
        ("HeadlineLine", 45.6), ("SectionSize", 18), ("SectionLine", 25.2),
        ("PanelTitleSize", 23), ("PanelTitleLine", 32.2), ("StripTitleSize", 21), ("StripTitleLine", 29.4),
        ("BrandSize", 24), ("InstrumentSize", 22), ("BadgeLine", 18.9)
    ];

    internal static bool Apply(ResourceDictionary resources, ReceiverTheme theme, bool? highContrast = null, int? scale = null)
    {
        var light = theme == ReceiverTheme.Light || theme == ReceiverTheme.System && WindowsUsesLight();
        bool useSystemContrast = highContrast ?? SystemParameters.HighContrast;
        double textScale = (scale ?? WindowsTextScale()) / 100d;
        foreach (var (key, size) in Typography)
            resources[key] = size * textScale;
        foreach (var (key, dark, bright) in Colors)
        {
            Brush brush;
            if (useSystemContrast)
                brush = key switch
                {
                    "Window" or "Nav" or "Chrome" or "Surface" or "Control" or "Hover" or "Pressed" or
                        "Selection" or "NavSelection" or "AppearanceSelection" or "AccentSurface" or
                        "WarningSurface" or "DangerSurface" or "CloseHover" => SystemColors.WindowBrush,
                    "Accent" or "AccentHover" or "AccentPressed" or "Focus" or "AccentLine" => SystemColors.HighlightBrush,
                    "AccentText" => SystemColors.HighlightTextBrush,
                    "Dim" => SystemColors.WindowTextBrush,
                    _ => SystemColors.WindowTextBrush
                };
            else
            {
                var solid = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? bright : dark));
                solid.Freeze();
                brush = solid;
            }
            resources[key + "Brush"] = brush;
        }
        return !light && !useSystemContrast;
    }

    private static int WindowsTextScale()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Accessibility", "TextScaleFactor", 100) is int scale
                ? Math.Clamp(scale, 100, 225) : 100;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        { return 100; }
    }

    private static bool WindowsUsesLight()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is not 0;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        { return true; }
    }
}
