using System.Globalization;
using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>全員がそろう日を増やす試算の表示（Kotlin <c>AllHandsView</c>）。欄の意味は <see cref="RestCapView"/> と同じ。</summary>
public sealed record AllHandsView(IReadOnlyList<AllHandsTrial.Row> Rows, int Total, bool Running, bool Stale, bool Failed)
{
    public int Done => Rows.Count;
}

/// <summary>「全員がそろう日を増やすと」の文（Kotlin <c>AllHandsText.kt</c>）。</summary>
public static class AllHandsText
{
    public const string Title = "全員がそろう日を増やすと";
    public const string Footer = "勤務表は自動では変えません。必須違反が増えるそろえ方は出しません。";
    public const string Apply = "この表にする";

    private static string Name(IReadOnlyList<string> groups, int g) => g >= 0 && g < groups.Count ? groups[g] : "?";

    public static string Intro(IReadOnlyList<AllHandsTrial.Gap> gaps, IReadOnlyList<string> groups) =>
        string.Join("・", gaps.Select(g => g.Group).Distinct().Select(g => Name(groups, g))) +
        $" がそろわない期間が {gaps.Count}つあります。1つずつそろえて組み直し、何が悪くなるかを調べます（最大で約{gaps.Count * AllHandsTrial.PerGapMs / 1000}秒）。";

    public static string Progress(AllHandsView v) => $"試しています… {v.Done}/{v.Total}";

    private static long Round(double x) => (long)Math.Floor(x + 0.5);
    private static string Num(double x) => Round(x).ToString("#,0", CultureInfo.InvariantCulture);

    public static string Range(AllHandsTrial.Gap g, string startDate) => DayText.Range(startDate, g.From, g.To);

    private static string Days(AllHandsTrial.Fix f, string startDate) => string.Join("・", f.Days.Select(j => DayText.Full(startDate, j)));

    /// <summary>行の見出し。グループが 2 つ以上あるときだけ名前を付け、1 日だけの期間は日を繰り返さない。</summary>
    public static string RowHead(AllHandsTrial.Row r, string startDate, IReadOnlyList<string> groups, bool named) =>
        (named ? Name(groups, r.Gap.Group) + " " : "") + (r.Gap.From == r.Gap.To ? "" : Range(r.Gap, startDate) + "：") + $"{Days(r.Fix!, startDate)} にそろう";

    /// <summary>要調整の重みの増減の 1 行（<see cref="RangeFixText"/> と共用）。</summary>
    public static string CostLine(double before, double after)
    {
        var d = after - before;
        if (Round(d) == 0) return "要調整の重みは変わらない";
        var pct = before > 0.0 ? $"約{(Math.Abs(d) / before * 100).ToString("0.0", CultureInfo.InvariantCulture)}%" : "";
        return $"要調整の重みが{pct}{(d > 0 ? "増える" : "減る")}（{(d > 0 ? "+" : "−")}{Num(Math.Abs(d))}）";
    }

    /// <summary>増える違反を重みの大きい順に 2 つ。無ければ null（<see cref="RangeFixText"/> と共用）。</summary>
    public static string? GrowLine(IReadOnlyDictionary<string, int> diff, Func<string, string> labelOf, string? except = null)
    {
        var up = diff.Where(x => x.Value > 0 && x.Key != except).OrderByDescending(x => x.Value * ObjectiveWeights.Of(x.Key)).ToList();
        return up.Count == 0 ? null : "増える：" + string.Join("、", up.Take(2).Select(x => $"{labelOf(x.Key)} +{x.Value}")) + (up.Count > 2 ? " ほか" : "");
    }

    /// <summary>行の 2 行目以降: 点の増減・増える違反（重みの大きい順に 2 つ）・残る不足・変わるマス。</summary>
    public static string RowDetail(AllHandsTrial.Fix f, Func<string, string> labelOf)
    {
        var hardDown = -f.Diff.Where(x => MirrorKeys.Hard.Contains(x.Key)).Sum(x => x.Value);
        var lines = new List<string>();
        if (hardDown > 0) lines.Add($"必須違反が{hardDown}件減る");
        lines.Add(CostLine(f.Before, f.After));
        if (GrowLine(f.Diff, labelOf, except: "allHands") is { } grow) lines.Add(grow);
        if (f.Diff.TryGetValue("allHands", out var all) && all >= 0) lines.Add("ほかの期間で、そろう日が減ります");
        if (f.ShortAfter > 0) lines.Add($"この期間は、まだ {f.ShortAfter}日足りません");
        lines.Add($"変わるマス {f.Changed}");
        return string.Join("\n", lines);
    }

    public static string ConfirmTitle(AllHandsTrial.Row r, string startDate) => $"{Range(r.Gap, startDate)} をそろえますか？";

    public static string ConfirmText(AllHandsTrial.Row r, string startDate, IReadOnlyList<string> groups) =>
        $"{Name(groups, r.Gap.Group)} の全員が {Days(r.Fix!, startDate)} に出勤します。\n要調整の重み {Num(r.Fix!.Before)}→{Num(r.Fix.After)}\n変わるマス {r.Fix.Changed}\n「元に戻す」で取り消せます。";

    /// <summary>試し終えた（または止めた）あとのまとめ。言うことが無ければ null＝行が言う。</summary>
    public static string? Summary(AllHandsView v, string startDate)
    {
        if (v.Running || v.Failed) return null;
        if (v.Done == 0) return "止めました。まだどこも試していません。";
        var lines = new List<string>();
        if (v.Done < v.Total) lines.Add($"途中で止めました（{v.Total}つのうち {v.Done}つを試しました）。");
        var none = v.Rows.Where(r => r.Fix is null).ToList();
        if (none.Count > 0) lines.Add("そろえ方が見つからなかった期間：" + string.Join("・", none.Select(r => Range(r.Gap, startDate))));
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }
}
