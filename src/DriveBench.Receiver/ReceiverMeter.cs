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
#if DB11
        using var scope = DriveBench.Transport.RemoteReceiver.Measure(Minimum < 0 ? "steering-draw" : "pedal-draw");
#endif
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

// Preserve the native TextBlock and its automation peer. Use native wrapping
// when a label cannot fit. Cached drawings keep the exact desired dimensions.
public sealed class MeterLabelPanel : StackPanel
{
    internal sealed record Label(string Text, Size Size, Drawing? Drawing);
    private Label? _label;
    private bool _cached;

    internal void Show(TextBlock child, Label label)
    {
        if (ReferenceEquals(label, _label)) return;
        bool sameSize = _label?.Size == label.Size;
        _label = label;
        System.Windows.Automation.AutomationProperties.SetName(child, label.Text);
        if (!_cached || !sameSize || label.Drawing == null) InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (_label is not { } label) return base.MeasureOverride(constraint);
        var child = (TextBlock)Children[0];
        _cached = label.Drawing != null && constraint.Width >= label.Size.Width &&
            !System.Windows.Automation.Peers.AutomationPeer.ListenerExists(System.Windows.Automation.Peers.AutomationEvents.PropertyChanged);
#if DB11
        using var scope = DriveBench.Transport.RemoteReceiver.Measure(_cached ? "label-cached" : "label-native");
#endif
        child.Text = _cached ? string.Empty : label.Text;
        if (!_cached) return base.MeasureOverride(constraint);
        child.Measure(constraint);
        return label.Size;
    }

    protected override Size ArrangeOverride(Size size)
    {
        if (!_cached) return base.ArrangeOverride(size);
        Children[0].Arrange(new Rect(size));
        return size;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        if (_cached && _label?.Drawing is { } content) drawing.DrawDrawing(content);
    }
}
