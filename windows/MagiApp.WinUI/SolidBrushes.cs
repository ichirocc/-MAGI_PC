using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace MagiApp.WinUI;

/// <summary>
/// 色ごとに 1 つの <see cref="SolidColorBrush"/> を使い回す（UI スレッド専用）。
/// 勤務表のセルは <c>ObservableProperty</c> で、値が参照で同じなら変更通知を出さない。毎回 new すると
/// 見た目が同じでも全セル（最大 930）の全ブラシが変更扱いになり、再描画のたびに全バインディングが更新されていた。
/// ここで返すブラシの <c>Color</c> は書き換えないこと（共有している）。
/// </summary>
internal static class SolidBrushes
{
    private static readonly Dictionary<Color, SolidColorBrush> Cache = new();

    public static SolidColorBrush Of(Color c)
    {
        if (!Cache.TryGetValue(c, out var b)) Cache[c] = b = new SolidColorBrush(c);
        return b;
    }
}
