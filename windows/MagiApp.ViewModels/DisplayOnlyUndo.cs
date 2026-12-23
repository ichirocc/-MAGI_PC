using MagiEngine.Model;

namespace MagiApp.ViewModels;

/// <summary>
/// 表示だけの変更（手動固定・表示色）の判定（Kotlin <c>MagiViewState.kt</c> の <c>DisplayOnlyUndo</c>）。
/// C# の record は一覧を参照で比べる＝写しが違えば「ほかの差あり」に倒れる（その場合は通常の元に戻す・検査の結果のまま）。
/// </summary>
public static class DisplayOnlyUndo
{
    /// <summary>変えた色の対象（記号・予約キー）。同じ対象への続けての変更だけを 1 段にまとめる目印。</summary>
    public static string ColorKey(IReadOnlyDictionary<string, string> old, IReadOnlyDictionary<string, string> now) =>
        string.Join(",", old.Keys.Union(now.Keys).Where(k => old.GetValueOrDefault(k) != now.GetValueOrDefault(k)).OrderBy(k => k, StringComparer.Ordinal));

    /// <summary>2 つの (設定, 盤面) の差が表示色だけか＝戻しても結果・他の案・直し方はそのまま使える。</summary>
    public static bool DiffersOnlyInColors(MagiState a, int[][] boardA, MagiState b, int[][] boardB) =>
        boardA.Length == boardB.Length && boardA.Zip(boardB).All(r => r.First.AsSpan().SequenceEqual(r.Second)) &&
        a with { ShiftColors = b.ShiftColors } == b;

    /// <summary>設定の差が手動固定・表示色だけか（盤面 Schedule は見ない＝検査の盤面は別に渡る）。<c>KeepDisplayOf</c> の判定。</summary>
    public static bool DiffersOnlyInPinsOrColors(MagiState a, MagiState b) =>
        a with { ShiftColors = b.ShiftColors, ManualPins = b.ManualPins, Schedule = b.Schedule } == b;
}
