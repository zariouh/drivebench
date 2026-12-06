using System.Windows;
using System.Windows.Controls;

namespace DriveBench.Receiver;

/// <summary>Fits complete sections into pages using the current work area and text metrics.</summary>
public sealed class ReceiverPage : Panel
{
    private readonly List<(UIElement Element, int Page)> _sections = [];
    public int PageIndex { get; private set; }
    public int PageCount { get; private set; } = 1;
    internal double LargestSection { get; private set; }
    private (int Page, int Count) _reported = (0, 1);
    public event EventHandler? PaginationChanged;

    internal void SelectPage(int page)
    {
        page = Math.Clamp(page, 0, PageCount - 1);
        if (PageIndex == page) return;
        PageIndex = page;
        InvalidateArrange();
    }

    protected override Size MeasureOverride(Size available)
    {
        _sections.Clear();
        LargestSection = 0;
        double height = 0, widest = 0, tallest = 0;
        int page = 0;
        foreach (UIElement section in InternalChildren)
        {
            section.Measure(new Size(available.Width, double.PositiveInfinity));
            if (section.Visibility == Visibility.Collapsed) continue;
            double needed = section.DesiredSize.Height;
            LargestSection = Math.Max(LargestSection, needed);
            if (height > 0 && height + needed > available.Height + 0.5)
            {
                tallest = Math.Max(tallest, height);
                page++;
                height = 0;
            }
            _sections.Add((section, page));
            height += needed;
            widest = Math.Max(widest, section.DesiredSize.Width);
        }
        PageCount = page + 1;
        PageIndex = Math.Min(PageIndex, page);
        return new Size(Math.Min(widest, available.Width), Math.Min(Math.Max(tallest, height), available.Height));
    }

    protected override Size ArrangeOverride(Size area)
    {
        double used = 0;
        foreach (var item in _sections)
            if (item.Page == PageIndex) used += item.Element.DesiredSize.Height;
        double y = Math.Max(0, (area.Height - used) / 2);
        foreach (var (section, page) in _sections)
        {
            bool current = page == PageIndex;
            var visibility = current ? Visibility.Visible : Visibility.Hidden;
            if (section.Visibility != visibility) section.Visibility = visibility;
            if (!current) continue;
            section.Arrange(new Rect(0, y, area.Width, section.DesiredSize.Height));
            y += section.DesiredSize.Height;
        }
        if (_reported != (PageIndex, PageCount))
        {
            _reported = (PageIndex, PageCount);
            Dispatcher.InvokeAsync(() => PaginationChanged?.Invoke(this, EventArgs.Empty));
        }
        return area;
    }
}
