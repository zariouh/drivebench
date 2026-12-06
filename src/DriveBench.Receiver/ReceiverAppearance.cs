using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace DriveBench.Receiver;

internal enum ReceiverTheme { System, Dark, Light }

internal static class ReceiverAppearance
{
    private static readonly (string Key, string Dark, string Light)[] Colors =
    [
        ("Window", "#12191D", "#F4F7F6"), ("Chrome", "#172126", "#E8EEEC"),
        ("Surface", "#1B262B", "#FFFFFF"), ("Control", "#223139", "#EDF3F0"),
        ("Selection", "#233B32", "#DCEFE5"),
        ("Divider", "#34474D", "#BDCCC7"), ("Outline", "#70848A", "#65817B"),
        ("Text", "#EDF4F1", "#182824"), ("Muted", "#B3C2C4", "#405A54"),
        ("Accent", "#A6EFBD", "#226247"), ("AccentText", "#12291B", "#FFFFFF"),
        ("Good", "#A6EFBD", "#205D44"), ("Warning", "#F2CF91", "#73501C"),
        ("Error", "#FFA9A8", "#922D2B"), ("Focus", "#A1CDFF", "#125EA8")
    ];

    internal static bool Apply(ResourceDictionary resources, ReceiverTheme theme, bool? highContrast = null, int? scale = null)
    {
        var light = theme == ReceiverTheme.Light || theme == ReceiverTheme.System && WindowsUsesLight();
        bool useSystemContrast = highContrast ?? SystemParameters.HighContrast;
        double textScale = (scale ?? WindowsTextScale()) / 100d;
        resources["BodySize"] = 14d * textScale;
        resources["CaptionSize"] = 12d * textScale;
        resources["HeadlineSize"] = 28d * textScale;
        resources["SectionSize"] = 23d * textScale;
        foreach (var (key, dark, bright) in Colors)
        {
            Brush brush;
            if (useSystemContrast)
                brush = key switch
                {
                    "Window" or "Chrome" or "Surface" or "Control" or "Selection" => SystemColors.WindowBrush,
                    "Accent" or "Focus" => SystemColors.HighlightBrush,
                    "AccentText" => SystemColors.HighlightTextBrush,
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
