using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace MagiApp.WinUI.Controls;

/// <summary>
/// 全部の要素を作ったまま並べる。勤務表は 31 行 × 32 列までなので、見えた分だけ作る <c>StackLayout</c> だと、
/// 送るたびにマスを作っては捨てて引っかかる（測定は windows/README.md の 2026-12-28）。
/// </summary>
public sealed partial class StackAllLayout : NonVirtualizingLayout
{
    public Orientation Orientation { get; set; } = Orientation.Vertical;

    protected override Size MeasureOverride(NonVirtualizingLayoutContext context, Size availableSize)
    {
        double along = 0, across = 0;
        foreach (var child in context.Children)
        {
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var (a, c) = Split(child.DesiredSize);
            along += a;
            across = Math.Max(across, c);
        }
        return Join(along, across);
    }

    protected override Size ArrangeOverride(NonVirtualizingLayoutContext context, Size finalSize)
    {
        double at = 0;
        var (_, across) = Split(finalSize);
        foreach (var child in context.Children)
        {
            var (a, _) = Split(child.DesiredSize);
            var size = Join(a, across);
            child.Arrange(Orientation == Orientation.Vertical ? new Rect(0, at, size.Width, size.Height) : new Rect(at, 0, size.Width, size.Height));
            at += a;
        }
        return finalSize;
    }

    private (double Along, double Across) Split(Size s) => Orientation == Orientation.Vertical ? (s.Height, s.Width) : (s.Width, s.Height);

    private Size Join(double along, double across) => Orientation == Orientation.Vertical ? new Size(across, along) : new Size(along, across);
}
