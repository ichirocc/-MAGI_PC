using MagiEngine.V6;
using MagiApp.WinUI.Views;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MagiApp.WinUI.Controls;

/// <summary>札（相談済み・原因の分類など、押せない短い印）。</summary>
internal static class TagChip
{
    /// <summary>MagiTagChip 相当（枠を引かず、同じ色の地 14% と読める字だけで見せる小さな札。Android 3.727.161）。</summary>
    public static Border Create(string text, string hex)
    {
        var c = ColorHex.Parse(hex, Colors.Gray);
        static byte Mix(byte v) => (byte)Math.Round(v * 0.14 + 255 * 0.86);   // 白に 14% で重ねた色（Kotlin compositeOver(surface)）
        var ground = $"#{Mix(c.R):X2}{Mix(c.G):X2}{Mix(c.B):X2}";
        var fg = ColorHex.Parse(ShiftAppearance.EnsureReadable(ground, ColorHex.ToHex(c)), Colors.Black);
        return new Border
        {
            Background = new SolidColorBrush(HighContrast.Ground(Windows.UI.Color.FromArgb(36, c.R, c.G, c.B))),
            BorderBrush = new SolidColorBrush(HighContrast.WindowText), BorderThickness = new Thickness(HighContrast.On ? 1 : 0),
            CornerRadius = (CornerRadius)Application.Current.Resources["MagiCornerCapsule"], Padding = new Thickness(12, 4, 12, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = text, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(HighContrast.Ink(fg)) },
        };
    }
}
