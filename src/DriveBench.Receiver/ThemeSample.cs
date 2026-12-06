using System.Windows;
using System.Windows.Media;

namespace DriveBench.Receiver;

/// <summary>The static window swatches in the Appearance choices.</summary>
public sealed class ThemeSample : FrameworkElement
{
    public string Theme { get; set; } = "Dark";

    private static readonly Swatch Dark = new("#18232D", "#34434E", "#1D2935", "#101922", "#33424E",
        "#72C9AD", "#AEBDC9", "#4D6172", "#253A46", "#36505D", "#98E3C6");
    private static readonly Swatch Light = new("#F6F8FA", "#CCD5DC", "#EDF1F4", "#E5ECF0", "#BCC9D2",
        "#4E9D87", "#566978", "#ADBBC6", "#E7EEF1", "#C4D3DB", "#327C64");

    protected override void OnRender(DrawingContext drawing)
    {
        if (ActualWidth < 32 || ActualHeight < 48) return;
        var area = new Rect(0.5, 0.5, ActualWidth - 1, ActualHeight - 1);
        var palette = Theme == "Light" ? Light : Dark;
        drawing.DrawRoundedRectangle(palette.Background, new Pen(palette.Line, 1), area, 5, 5);
        drawing.PushClip(new RectangleGeometry(area, 5, 5));
        double side = ActualWidth / 4;
        var start = Theme == "System" ? Light : palette;
        if (Theme == "System")
            drawing.DrawRectangle(Light.Background, null, new Rect(1, 1, ActualWidth / 2, ActualHeight - 2));
        drawing.DrawRectangle(start.Caption, null, new Rect(1, 1, Theme == "System" ? ActualWidth / 2 : ActualWidth - 2, 14));
        drawing.DrawRectangle(start.Navigation, null, new Rect(1, 15, side, ActualHeight - 15));
        for (int i = 0; i < 3; i++)
        {
            drawing.DrawEllipse(start.Heading, null, new Point(7 + i * 6, 8), 1.5, 1.5);
            drawing.DrawRectangle(i == 0 ? start.Selected : start.Muted, null, new Rect(7, 25 + i * 9, side - 14, 4));
        }
        double left = side + 10;
        double content = ActualWidth - left - 10;
        drawing.DrawRectangle(start.Heading, null, new Rect(left, 25, content * .55, 4));
        drawing.DrawRectangle(palette.Subtitle, null, new Rect(left, 34, content * .8, 3));
        drawing.DrawRoundedRectangle(palette.Panel, new Pen(palette.PanelLine, 1), new Rect(left, 43, content / 2 - 3, 9), 2, 2);
        drawing.DrawRoundedRectangle(palette.Panel, new Pen(palette.PanelLine, 1), new Rect(left + content / 2 + 3, 43, content / 2 - 3, 9), 2, 2);
        drawing.DrawRectangle(palette.Accent, null, new Rect(left + content * .72, 59, content * .28, 5));
        drawing.Pop();
    }

    private sealed class Swatch(params string[] colors)
    {
        private readonly Brush[] _brushes = colors.Select(value =>
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
            brush.Freeze();
            return (Brush)brush;
        }).ToArray();

        internal Brush Background => _brushes[0];
        internal Brush Line => _brushes[1];
        internal Brush Caption => _brushes[2];
        internal Brush Navigation => _brushes[3];
        internal Brush Muted => _brushes[4];
        internal Brush Selected => _brushes[5];
        internal Brush Heading => _brushes[6];
        internal Brush Subtitle => _brushes[7];
        internal Brush Panel => _brushes[8];
        internal Brush PanelLine => _brushes[9];
        internal Brush Accent => _brushes[10];
    }
}
