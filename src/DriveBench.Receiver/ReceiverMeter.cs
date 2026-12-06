using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DriveBench.Receiver;

public sealed class ReceiverMeter : ProgressBar
{
    protected override void OnValueChanged(double previous, double current)
    {
        base.OnValueChanged(previous, current);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        var width = ActualWidth;
        var middle = ActualHeight / 2;
        drawing.DrawRoundedRectangle(Background, null, new Rect(0, middle - 4, width, 8), 4, 4);
        if (Maximum <= Minimum || width <= 0) return;
        var position = width * (Value - Minimum) / (Maximum - Minimum);
        if (Minimum < 0)
        {
            var center = width * -Minimum / (Maximum - Minimum);
            drawing.PushOpacity(.7);
            drawing.DrawRoundedRectangle(Foreground, null,
                new Rect(Math.Min(center, position), middle - 4, Math.Abs(position - center), 8), 2, 2);
            drawing.Pop();
            drawing.DrawRectangle(BorderBrush, null, new Rect(center, middle - 8, 1, 16));
            drawing.PushOpacity(.12);
            drawing.DrawEllipse(Foreground, null, new Point(position, middle), 11, 11);
            drawing.Pop();
            drawing.DrawEllipse(Foreground, null, new Point(position, middle), 7, 7);
        }
        else if (position > 0)
        {
            drawing.DrawRoundedRectangle(Foreground, null, new Rect(0, middle - 4, position, 8), 4, 4);
        }
    }
}
