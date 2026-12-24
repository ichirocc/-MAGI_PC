using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace MagiApp.WinUI.Controls;

/// <summary>
/// 幅に合わせて列の数を変える段組み（パソコンの画面を横いっぱいに使う）。子 1 つ＝1 列。
/// 幅が足りないときは、入りきらない子を最後の列の下へ積む（3 列 → 2 列 → 1 列）。中身の無い子は列を取らない。
/// </summary>
public sealed class ResponsiveColumns : Panel
{
    public static readonly DependencyProperty MinColumnWidthProperty = DependencyProperty.Register(
        nameof(MinColumnWidth), typeof(double), typeof(ResponsiveColumns), new PropertyMetadata(400.0, OnLayoutChanged));
    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
        nameof(Gap), typeof(double), typeof(ResponsiveColumns), new PropertyMetadata(20.0, OnLayoutChanged));
    /// <summary>列の幅の比（子に付ける。既定 1）。</summary>
    public static readonly DependencyProperty WeightProperty = DependencyProperty.RegisterAttached(
        "Weight", typeof(double), typeof(ResponsiveColumns), new PropertyMetadata(1.0));

    public double MinColumnWidth { get => (double)GetValue(MinColumnWidthProperty); set => SetValue(MinColumnWidthProperty, value); }
    public double Gap { get => (double)GetValue(GapProperty); set => SetValue(GapProperty, value); }
    public static double GetWeight(DependencyObject o) => (double)o.GetValue(WeightProperty);
    public static void SetWeight(DependencyObject o, double v) => o.SetValue(WeightProperty, v);

    private static void OnLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((ResponsiveColumns)d).InvalidateMeasure();

    private List<UIElement> _shown = new();
    private double[] _widths = Array.Empty<double>();

    private double[] WidthsFor(double total, int count)
    {
        if (count == 0) return Array.Empty<double>();
        if (double.IsInfinity(total)) return new[] { total };
        var cols = Math.Clamp((int)((total + Gap) / (MinColumnWidth + Gap)), 1, count);
        var room = Math.Max(0, total - Gap * (cols - 1));
        var sum = _shown.Take(cols).Sum(GetWeight);
        return _shown.Take(cols).Select(c => room * GetWeight(c) / sum).ToArray();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _shown = Children.Where(c => c.Visibility == Visibility.Visible).ToList();
        _widths = WidthsFor(availableSize.Width, _shown.Count);
        MeasureShown();
        if (_shown.RemoveAll(c => c.DesiredSize.Height <= 0) > 0)
        {
            _widths = WidthsFor(availableSize.Width, _shown.Count);
            MeasureShown();
        }
        var heights = new double[Math.Max(1, _widths.Length)];
        for (var i = 0; i < _shown.Count; i++)
        {
            var c = Math.Min(i, _widths.Length - 1);
            heights[c] += (heights[c] > 0 ? Gap : 0) + _shown[i].DesiredSize.Height;
        }
        var width = double.IsInfinity(availableSize.Width) ? _shown.Select(c => c.DesiredSize.Width).DefaultIfEmpty(0).Max() : availableSize.Width;
        return new Size(width, heights.Max());
    }

    private void MeasureShown()
    {
        for (var i = 0; i < _shown.Count; i++) _shown[i].Measure(new Size(_widths[Math.Min(i, _widths.Length - 1)], double.PositiveInfinity));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var c in Children) if (!_shown.Contains(c)) c.Arrange(new Rect(0, 0, 0, 0));
        if (_shown.Count == 0) return finalSize;
        var widths = double.IsInfinity(_widths[0]) ? new[] { finalSize.Width } : _widths;
        var y = new double[widths.Length];
        for (var i = 0; i < _shown.Count; i++)
        {
            var c = Math.Min(i, widths.Length - 1);
            var x = widths.Take(c).Sum() + Gap * c;
            if (y[c] > 0) y[c] += Gap;
            _shown[i].Arrange(new Rect(x, y[c], widths[c], _shown[i].DesiredSize.Height));
            y[c] += _shown[i].DesiredSize.Height;
        }
        return finalSize;
    }
}
