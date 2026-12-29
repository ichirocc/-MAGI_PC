using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace MagiApp.WinUI.Controls;

/// <summary>横に並べ、入りきらない分は次の段へ送る。</summary>
public sealed partial class WrapRow : Panel
{
    public double Gap { get; set; } = 16;
    public double RowGap { get; set; } = 6;

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var c in Children) c.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        return Place(availableSize.Width, null);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Place(finalSize.Width, (c, r) => c.Arrange(r));
        return finalSize;
    }

    private Size Place(double width, Action<UIElement, Rect>? put)
    {
        double y = 0, widest = 0;
        for (var i = 0; i < Children.Count;)
        {
            double x = 0, height = 0;
            var end = i;
            while (end < Children.Count && (end == i || x + Children[end].DesiredSize.Width <= width + 0.5))
            {
                x += Children[end].DesiredSize.Width + Gap;
                height = Math.Max(height, Children[end].DesiredSize.Height);
                end++;
            }
            widest = Math.Max(widest, x - Gap);
            for (x = 0; i < end; i++)
            {
                var size = Children[i].DesiredSize;
                put?.Invoke(Children[i], new Rect(x, y + (height - size.Height) / 2, size.Width, size.Height));
                x += size.Width + Gap;
            }
            y += height + RowGap;
        }
        return new Size(Math.Min(widest, width), Math.Max(0, y - RowGap));
    }
}
