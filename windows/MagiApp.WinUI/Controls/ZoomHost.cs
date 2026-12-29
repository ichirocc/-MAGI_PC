using MagiApp.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace MagiApp.WinUI.Controls;

/// <summary>
/// 中身を縮めて（広げて）表示する。中身には「幅 ÷ 倍率」の広さを渡すので、縮めると一度に多く入る。
/// 別の層に出る確認の画面・小窓・説明の吹き出しには効かない。
/// </summary>
public sealed partial class ZoomHost : Panel
{
    private readonly ScaleTransform _transform = new();
    private UiZoom? _zoom;

    public double Scale => _transform.ScaleX;

    public void Attach(UiZoom zoom)
    {
        _zoom = zoom;
        zoom.Changed += InvalidateMeasure;
        // Windows の拡大率が分かるのは画面に載ってから。別の画面へ移すと変わる。
        Loaded += (_, _) => { XamlRoot.Changed += (_, _) => InvalidateMeasure(); InvalidateMeasure(); };
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var s = _zoom?.ScaleFor(availableSize.Width, XamlRoot?.RasterizationScale ?? 1) ?? 1;
        if (s != _transform.ScaleX) _transform.ScaleX = _transform.ScaleY = s;
        foreach (var c in Children)
        {
            c.RenderTransform = _transform;
            c.Measure(new Size(availableSize.Width / s, availableSize.Height / s));
        }
        return availableSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var c in Children) c.Arrange(new Rect(0, 0, finalSize.Width / Scale, finalSize.Height / Scale));
        return finalSize;
    }
}
