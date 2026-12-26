using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml.Controls;

namespace MagiApp.WinUI;

/// <summary>
/// パネルの中身を作り直す前に、前回と同じ中身かを確かめる（ちらつき・ガタツキ対策）。
/// 再描画は作成中の進み具合のたびに来るので、毎回 <c>Children.Clear()</c> して作り直すと、ボタンの押下中の見た目・
/// 読み上げ・スクロールの位置が崩れ、高さが一瞬変わって下の部品が揺れていた。
/// <paramref name="sig"/> には、作る中身を決める値（文字・色・押したときの行き先）を全部入れること。
/// </summary>
internal static class PanelCache
{
    private static readonly ConditionalWeakTable<Panel, StrongBox<string>> Last = new();

    /// <summary>前回と同じなら true（作り直さない）。違えば記録して false。</summary>
    public static bool Same(Panel panel, string sig)
    {
        if (HighContrast.On) sig = $"{HighContrast.Window}{HighContrast.WindowText}|{sig}";
        var box = Last.GetOrCreateValue(panel);
        if (box.Value == sig) return true;
        box.Value = sig;
        return false;
    }

    /// <summary>パネルを外から空にしたとき、次の描画で必ず作り直すように記録を消す。</summary>
    public static void Forget(Panel panel) => Last.Remove(panel);
}
