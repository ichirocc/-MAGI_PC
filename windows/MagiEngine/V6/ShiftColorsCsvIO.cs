using System.Text.RegularExpressions;
using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// シフトの色だけの CSV（「記号,色」の 2 列）。Kotlin原本 <c>ShiftColorsCsvIO</c>（<c>ScheduleCsvBridge.kt</c>）の移植。
/// 違反の色（<c>__vio__</c> などの予約キー）は扱わない。書き出しは色を変えてある記号だけ。
/// 取り込みは載っている記号だけを上書きし、載っていない記号の色は変えない（表示専用で、欠けても業務に影響しない）。
/// </summary>
public static class ShiftColorsCsvIO
{
    /// <param name="UnknownKigou">今のシフトに無い記号（記号→行数）。反映しない。</param>
    /// <param name="InvalidHex">"#rrggbb" でない色（記号→行数）。反映しない。</param>
    public sealed record UpsertResult(
        MagiState State, int Updated,
        IReadOnlyDictionary<string, int> UnknownKigou, IReadOnlyDictionary<string, int> InvalidHex);

    private static readonly Regex HexRe = new("^#[0-9a-fA-F]{6}\\z", RegexOptions.CultureInvariant);

    private static string Cell(IReadOnlyList<string> r, int idx) => (idx < r.Count ? r[idx] : "").Trim();

    public static string Build(MagiState state)
    {
        var sb = new System.Text.StringBuilder();
        CsvUtil.AppendCsvRow(sb, new List<string> { "記号", "色" });
        foreach (var sh in state.Shifts)
            if (state.ShiftColors.TryGetValue(sh.Kigou, out var hex))
                CsvUtil.AppendCsvRow(sb, new List<string> { sh.Kigou, hex });
        return sb.ToString();
    }

    /// <returns>null は解析できないとき（空・引用符が閉じていない）だけ。反映 0 件でも本体を返す。</returns>
    public static UpsertResult? ParseUpsert(string text, MagiState state)
    {
        var parsed = CsvUtil.ParseCsvFull(text);
        if (parsed.UnclosedQuote || parsed.Rows.Count == 0) return null;
        var known = state.Shifts.Select(s => s.Kigou).ToHashSet();
        var m = new Dictionary<string, string>(state.ShiftColors);
        var updated = 0;
        var unknown = new Dictionary<string, int>();
        var invalid = new Dictionary<string, int>();
        foreach (var r in CsvUtil.CsvBody(parsed.Rows, "記号"))
        {
            var kigou = Cell(r, 0);
            var hex = Cell(r, 1);
            if (kigou.Length == 0) continue;
            if (!known.Contains(kigou)) { unknown[kigou] = unknown.GetValueOrDefault(kigou) + 1; continue; }
            if (!HexRe.IsMatch(hex)) { invalid[kigou] = invalid.GetValueOrDefault(kigou) + 1; continue; }
            m[kigou] = hex;
            updated++;
        }
        return new UpsertResult(state with { ShiftColors = m }, updated, unknown, invalid);
    }
}
