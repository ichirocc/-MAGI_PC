using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MagiApp.WinUI.Controls;

/// <summary>知らせの面（必須の問題・注意・補足・うまくいったこと）。字の色は <see cref="TextBrush"/> で同じ組から取る。</summary>
public static class Notice
{
    public enum Kind { Error, Warn, Info, Ok }

    private static string Role(Kind kind) => kind switch { Kind.Error => "ErrorContainer", Kind.Warn => "WarnContainer", Kind.Ok => "TertiaryContainer", _ => "SecondaryContainer" };

    public static Brush TextBrush(Kind kind) => (Brush)Application.Current.Resources[$"MagiOn{Role(kind)}Brush"];

    public static Border Create(Kind kind, UIElement child) => new()
    {
        Background = (Brush)Application.Current.Resources[$"Magi{Role(kind)}Brush"],
        CornerRadius = (CornerRadius)Application.Current.Resources["MagiCornerXS"],
        Padding = new Thickness(12),
        Child = child,
    };
}
