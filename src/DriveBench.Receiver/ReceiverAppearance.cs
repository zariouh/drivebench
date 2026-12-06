using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace DriveBench.Receiver;

internal enum ReceiverTheme { System, Dark, Light }

internal static class ReceiverAppearance
{
    private static readonly (string Key, string Dark, string Light)[] Colors =
    [
        ("Window", "#101820", "#F2F6F8"), ("Chrome", "#121D26", "#F8FAFB"),
        ("Surface", "#16232D", "#FFFFFF"), ("Control", "#1C2C37", "#E7EFF3"),
        ("Hover", "#273B48", "#D9E7ED"), ("Pressed", "#304552", "#CFDFE7"),
        ("Selection", "#1C3637", "#DBECE7"), ("Disabled", "#26333D", "#E4EBEE"),
        ("DisabledText", "#90A2B0", "#526876"),
        ("Divider", "#2C3C48", "#CBD8DF"), ("Outline", "#617987", "#6C8793"),
        ("Text", "#EDF3F7", "#172C3B"), ("Muted", "#B0BCC8", "#435D6D"),
        ("Accent", "#87DCC3", "#165D50"), ("AccentText", "#102820", "#FFFFFF"),
        ("AccentHover", "#A0E5D1", "#104D43"), ("AccentPressed", "#71C4AE", "#0D4038"),
        ("Good", "#87DCC3", "#176350"), ("Warning", "#F0CA8A", "#815013"),
        ("Error", "#F1A8AE", "#94374A"), ("DangerSurface", "#352832", "#F7E8EA"),
        ("Focus", "#A4D2EE", "#125B97")
    ];

    internal static bool Apply(ResourceDictionary resources, ReceiverTheme theme, bool? highContrast = null, int? scale = null)
    {
        var light = theme == ReceiverTheme.Light || theme == ReceiverTheme.System && WindowsUsesLight();
        bool useSystemContrast = highContrast ?? SystemParameters.HighContrast;
        double textScale = (scale ?? WindowsTextScale()) / 100d;
        resources["BodySize"] = 14d * textScale;
        resources["CaptionSize"] = 13d * textScale;
        resources["HeadlineSize"] = 29d * textScale;
        resources["CompactHeadlineSize"] = 24d * textScale;
        resources["SectionSize"] = 23d * textScale;
        resources["BrandSize"] = 16d * textScale;
        resources["InstructionSize"] = 14d * textScale;
        foreach (var (key, dark, bright) in Colors)
        {
            Brush brush;
            if (useSystemContrast)
                brush = key switch
                {
                    "Window" or "Chrome" or "Surface" or "Control" or "Hover" or "Pressed" or "Selection" or "Disabled" or "DangerSurface" => SystemColors.WindowBrush,
                    "Accent" or "AccentHover" or "AccentPressed" or "Focus" => SystemColors.HighlightBrush,
                    "AccentText" => SystemColors.HighlightTextBrush,
                    "DisabledText" => SystemColors.GrayTextBrush,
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
