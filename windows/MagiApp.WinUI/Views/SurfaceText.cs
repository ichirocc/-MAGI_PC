using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MagiApp.WinUI.Views;

/// <summary>
/// 色つきの面に置く文字ボタンの字の色（Kotlin <c>MagiTextButton(contentColor)</c>）。
/// HyperlinkButton は重ねた時・押した時に字をアクセント色へ替えるので、面の on 色を 3 つの状態すべてに効かせる。
/// </summary>
internal static class SurfaceText
{
    /// <summary>その場で作るボタン用（画面に出す前に呼ぶ）。</summary>
    public static HyperlinkButton On(HyperlinkButton b, Brush fg)
    {
        b.Foreground = fg;
        b.Resources["HyperlinkButtonForegroundPointerOver"] = fg;
        b.Resources["HyperlinkButtonForegroundPressed"] = fg;
        return b;
    }

    /// <summary>XAML に置いたままのボタン用。字の色は中の TextBlock が持つ（カードの段が替わっても追従する）。</summary>
    public static void Set(HyperlinkButton b, string text, Brush fg)
    {
        b.Content = new TextBlock { Text = text, Foreground = fg, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(b, text);
    }
}
