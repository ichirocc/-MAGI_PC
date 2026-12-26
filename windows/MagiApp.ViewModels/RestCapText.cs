using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>休の上限を試した結果の表示（Kotlin <c>RestCapView</c>）。Unsettled＝設定を変えなくてもまだ良くなる勤務表なので日ごとの比較をしなかった。
/// Total＝試す日数、Running＝試している最中、Stale＝試したあとで勤務表か設定が変わった。</summary>
public sealed record RestCapView(IReadOnlyList<RestCapTrial.Row> Rows, int Total, bool Running, bool Stale, bool Failed, bool Unsettled = false)
{
    public int Done => Rows.Count;
}

/// <summary>「休の上限を増やすと良くなる日」の文（Kotlin <c>RestCapText.kt</c>）。</summary>
public static class RestCapText
{
    public const string Title = "休の上限を増やすと良くなる日";
    public const string Footer = "上限は自動では変えません。必須が増える日は「良くなる」に入れません。";
    public const string StaleText = "勤務表か設定が変わりました。もう一度試してください。";
    public const string FailedText = "計算の途中で止まりました。もう一度お試しください。";
    public const string UnsettledText = "この勤務表は、設定を変えなくてもまだ良くなります。先に作り直してから試してください。";
    public const string Start = "試す";
    public const string Retry = "もう一度試す";
    public const string Stop = "止める";
    public const string Edit = "この日の上限を見直す";

    /// <summary>押す前の説明。所要は対照の 1 回を足した秒数。</summary>
    public static string Intro(int days) =>
        $"休の上限が 0 人の日が {days}日あります。1日ずつ上限を 1 人にして組み直し、良くなるかを調べます（約{Seconds(days)}秒）。";

    public static int Seconds(int days) => (int)((days + 1) * RestCapTrial.PerDayMs / 1000);

    public static string Progress(RestCapView v) => $"試しています… {v.Done}/{v.Total}日";

    /// <summary>良くなる日の 1 行目。</summary>
    public static string RowHead(RestCapTrial.Row r, string startDate) => DayText.Full(startDate, r.Day) + "：" +
        (r.Hard < r.HardControl ? "必須違反が減る" : $"要調整の重みが約{r.DropPercent}%減る");

    /// <summary>2 行目。人数は上限 1 人で組み直した盤面で実際に休む人の数（上限を超えることもある）。</summary>
    public static string RowPeople(RestCapTrial.Row r) => $"この日に休む人 {r.RestBefore}人→{r.RestAfter}人" + (r.RestAfter > 1 ? "（上限 1 人を超えます）" : "");

    /// <summary>試し終えた（または止めた）あとのまとめ。良くなる日があって最後まで試したときは null＝行が言う。</summary>
    public static string? Summary(RestCapView v, string startDate)
    {
        if (v.Running || v.Failed) return null;
        if (v.Unsettled) return UnsettledText;
        var helps = v.Rows.Any(r => r.Helps);
        if (v.Done < v.Total)
            return v.Done == 0 ? "止めました。まだどの日も試していません。"
                : $"途中で止めました（{v.Total}日のうち {v.Done}日を試しました）。" + (helps ? "" : "試した日は、はっきりとは良くなりませんでした。");
        if (!helps) return "どの日も、上限を増やしてもはっきりとは良くなりませんでした。";
        var flat = v.Rows.Where(r => !r.Helps).Select(r => DayText.Short(startDate, r.Day)).ToList();
        return flat.Count == 0 ? null : "はっきりとは良くならなかった日：" + string.Join("・", flat);
    }
}
