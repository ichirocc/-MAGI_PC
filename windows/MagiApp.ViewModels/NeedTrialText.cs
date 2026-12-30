using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>必要人数を 1 人減らして試した結果の表示（Kotlin <c>NeedTrialView</c>）。欄の意味は <see cref="RestCapView"/> と同じ。Total が null＝試す所をまだ選んでいる。</summary>
public sealed record NeedTrialView(IReadOnlyList<NeedTrial.Row> Rows, int? Total, bool Running, bool Stale, bool Failed, bool Unsettled = false)
{
    public int Done => Rows.Count;
}

/// <summary>「必要人数を減らすと良くなる日」の文（Kotlin <c>NeedTrialText.kt</c>）。</summary>
public static class NeedTrialText
{
    public const string Title = "必要人数を減らすと良くなる日";
    public const string Footer = "必要人数は自動では変えません。人数を減らしてよいかは、業務の都合で判断してください。";
    public const string Edit = "この日の必要人数を見直す";

    public static string Intro() =>
        $"人手がちょうどの日とシフトから、効きそうな所を最大 {NeedTrial.MaxSpots}か所選びます。1か所ずつ必要人数を 1 人減らして組み直し、良くなるかを調べます（最大で約{Seconds()}秒）。";

    /// <summary>対照の 1 回を足した秒数。</summary>
    public static int Seconds() => (int)((NeedTrial.MaxSpots + 1) * RestCapTrial.PerDayMs / 1000);

    public static string Progress(NeedTrialView v) => v.Total is null ? "試す所を選んでいます…" : $"試しています… {v.Done}/{v.Total}か所";

    private static string Symbol(NeedTrial.Row r, IReadOnlyList<string> shifts) => r.Spot.Shift < shifts.Count ? shifts[r.Spot.Shift] : "?";

    public static string RowHead(NeedTrial.Row r, string startDate, IReadOnlyList<string> shifts) =>
        $"{DayText.Full(startDate, r.Spot.Day)} {Symbol(r, shifts)}：" + (r.Hard < r.HardControl ? "必須違反が減る" : $"要調整の重みが約{r.DropPercent}%減る");

    /// <summary>人数は、組み直した盤面でその日にそのシフトへ就く人の数。</summary>
    public static string RowPeople(NeedTrial.Row r, IReadOnlyList<string> shifts) => $"この日の {Symbol(r, shifts)} {r.Before}人→{r.After}人";

    /// <summary>試し終えた（または止めた）あとのまとめ。言うことが無ければ null＝行が言う。</summary>
    public static string? Summary(NeedTrialView v, string startDate, IReadOnlyList<string> shifts)
    {
        if (v.Running || v.Failed) return null;
        if (v.Unsettled) return RestCapText.UnsettledText;
        if (v.Total is not { } total) return "止めました。まだどこも試していません。";
        if (total == 0) return "1 人減らすだけで良くなりそうな所は見つかりませんでした。";
        if (v.Done == 0) return "止めました。まだどこも試していません。";
        var helps = v.Rows.Any(r => r.Helps);
        if (v.Done < total)
            return $"途中で止めました（{total}か所のうち {v.Done}か所を試しました）。" + (helps ? "" : "試した所は、はっきりとは良くなりませんでした。");
        if (!helps) return $"試した{total}か所は、1 人減らしてもはっきりとは良くなりませんでした。";
        var flat = v.Rows.Where(r => !r.Helps).Select(r => $"{DayText.Short(startDate, r.Spot.Day)} {Symbol(r, shifts)}").ToList();
        return flat.Count == 0 ? null : "はっきりとは良くならなかった所：" + string.Join("・", flat);
    }
}
