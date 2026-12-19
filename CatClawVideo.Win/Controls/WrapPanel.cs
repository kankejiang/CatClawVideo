using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace CatClawVideo.Win.Controls;

/// <summary>简单横向换行面板：按可用宽度把子项从左到右排，放不下就换行；用于搜索热词/历史/站点标签。</summary>
public sealed class WrapPanel : Panel
{
    public double HorizontalSpacing { get; set; } = 8;
    public double VerticalSpacing { get; set; } = 8;

    protected override Size MeasureOverride(Size availableSize)
    {
        var widthLimit = double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : Math.Max(0, availableSize.Width);
        double x = 0, y = 0, rowHeight = 0, maxWidth = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                continue;
            }
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > widthLimit)
            {
                x = 0;
                y += rowHeight + VerticalSpacing;
                rowHeight = 0;
            }
            x += size.Width;
            maxWidth = Math.Max(maxWidth, x);
            rowHeight = Math.Max(rowHeight, size.Height);
            x += HorizontalSpacing;
        }
        var height = Children.Count == 0 ? 0 : y + rowHeight;
        return new Size(double.IsInfinity(widthLimit) ? maxWidth : Math.Min(widthLimit, Math.Max(maxWidth, 0)), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var widthLimit = Math.Max(0, finalSize.Width);
        double x = 0, y = 0, rowHeight = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                continue;
            }
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > widthLimit)
            {
                x = 0;
                y += rowHeight + VerticalSpacing;
                rowHeight = 0;
            }
            child.Arrange(new Rect(x, y, size.Width, size.Height));
            x += size.Width + HorizontalSpacing;
            rowHeight = Math.Max(rowHeight, size.Height);
        }
        return finalSize;
    }
}
