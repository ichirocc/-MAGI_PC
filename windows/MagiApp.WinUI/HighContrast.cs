using System.Runtime.InteropServices;
using MagiApp.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace MagiApp.WinUI;

/// <summary>
/// Windows のハイコントラスト。<c>Styles/MagiTheme.xaml</c> の Magi…Brush は画面全体で 1 つずつを共有しているので、
/// その色を OS の色へ書き換えると、開いている画面にもすぐ効く。シフトや違反の色のようにその場で作る色は
/// <see cref="Ink"/>・<see cref="Ground"/> を通し、<see cref="Changed"/> で描き直す。
/// </summary>
internal static class HighContrast
{
    private static ThemeSettings? _theme;   // 参照を放すと Changed が届かなくなる
    private static readonly Windows.UI.ViewManagement.UISettings SystemColors = new();
    private static (bool On, Color Window, Color Text, Color Highlight, Color HighlightText) _now;

    public static bool On => _now.On;
    public static Color Window => _now.Window;
    public static Color WindowText => _now.Text;
    public static Color Highlight => _now.Highlight;

    /// <summary>入り切り・配色が変わった（UI スレッド）。</summary>
    public static event Action? Changed;

    /// <summary>字・印・枠の色。</summary>
    public static Color Ink(Color c) => On ? WindowText : c;

    /// <summary>地の色（透明は透明のまま）。</summary>
    public static Color Ground(Color c) => On && c.A > 0 ? Window : c;

    /// <summary><see cref="Ink"/> で塗った丸の上に置く字の色。</summary>
    public static Color OnInk(Color c) => On ? Window : c;

    public static void Watch(Window window)
    {
        var queue = window.DispatcherQueue;
        try
        {
            _theme = ThemeSettings.CreateForWindowId(window.AppWindow.Id);
            _theme.Changed += (_, _) => queue.TryEnqueue(Update);
            SystemColors.ColorValuesChanged += (_, _) => queue.TryEnqueue(Update);   // 入れたまま別の配色へ替えたとき
            Update();
        }
        catch (Exception e)
        {
            StartupDiagnostics.Log("ハイコントラストの確認に失敗", e);
        }
    }

    private static void Update()
    {
        var on = _theme!.HighContrast;
        var next = on ? (on, SysColor(5), SysColor(8), SysColor(13), SysColor(14)) : default;   // COLOR_WINDOW・WINDOWTEXT・HIGHLIGHT・HIGHLIGHTTEXT
        if (next == _now) return;
        _now = next;
        foreach (var dict in Application.Current.Resources.MergedDictionaries)
        {
            if (!dict.ContainsKey("MagiPrimaryBrush")) continue;
            foreach (var key in dict.Keys.OfType<string>().Where(k => k.StartsWith("Magi", StringComparison.Ordinal) && k.EndsWith("Brush", StringComparison.Ordinal)).ToList())
            {
                ((SolidColorBrush)dict[key]).Color = !on ? (Color)dict[key[..^"Brush".Length] + "Color"] : A11y.HighContrastRoleOf(key) switch
                {
                    A11y.HighContrastRole.Window => _now.Window,
                    A11y.HighContrastRole.Highlight => _now.Highlight,
                    A11y.HighContrastRole.HighlightText => _now.HighlightText,
                    _ => _now.Text,
                };
            }
        }
        Changed?.Invoke();
    }

    private static Color SysColor(int index)
    {
        var c = GetSysColor(index);
        return Color.FromArgb(255, (byte)c, (byte)(c >> 8), (byte)(c >> 16));
    }

    [DllImport("user32.dll")]
    private static extern uint GetSysColor(int index);
}
