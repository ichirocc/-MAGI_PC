using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>希望を 1 件ずつ外して試した結果の表示（Kotlin <c>WishConsultView</c>）。欄の意味は <see cref="RestCapView"/> と同じ。</summary>
public sealed record WishConsultView(IReadOnlyList<WishConsult.Row> Rows, int Total, bool Running, bool Stale, bool Failed, bool Unsettled = false)
{
    public int Done => Rows.Count;
}

/// <summary>同じ日の希望をまとめた 1 行。Rows は良くなる順。</summary>
public sealed record WishConsultGroup(int Day, IReadOnlyList<WishConsult.Row> Rows)
{
    public WishConsult.Row Best => Rows[0];
}

/// <summary>「相談すると良くなる希望」の文（Kotlin <c>WishConsultText.kt</c>）。</summary>
public static class WishConsultText
{
    public const string Title = "相談すると良くなる希望";
    public const string Footer = "希望は自動では外しません。1人だけ相談したときの見込みで、作り直した結果とは違うことがあります。";
    public const string Edit = "この日の希望を見直す";
    public const int Show = 5, Names = 4;

    /// <summary>長くてかかる秒数（日ごとの比べる元と、希望 1 件ずつ）。</summary>
    public static int Seconds(int wishes, int days, int threads)
    {
        int Rounds(int n) => (n + threads - 1) / threads;
        return (int)((Rounds(days) + Rounds(wishes)) * WishConsult.PerSolveMs / 1000);
    }

    public static string Intro(int wishes, int seconds) =>
        $"希望 {wishes}件を1件ずつ外して前後{WishConsult.Half}日を組み直し、勤務表が良くなるかを調べます（長くて約{seconds}秒）。";

    public static string Progress(WishConsultView v) => $"試しています… {v.Done}/{v.Total}件";

    /// <summary>はっきり良くなる希望だけを、良くなる順に。</summary>
    public static IReadOnlyList<WishConsultGroup> Groups(IEnumerable<WishConsult.Row> rows) =>
        rows.Where(r => r.Helps).OrderBy(r => r.Hard - r.HardControl).ThenByDescending(r => r.Drop).ThenBy(r => r.Cell.Day).ThenBy(r => r.Cell.Staff)
            .GroupBy(r => r.Cell.Day).Select(g => new WishConsultGroup(g.Key, g.ToList())).ToList();

    public static string Head(WishConsultGroup g, string startDate) =>
        $"{DayText.Full(startDate, g.Day)}：" + (g.Best.Hard < g.Best.HardControl ? "必須違反が減る" : $"要調整の重みが約{g.Best.DropPercent}%減る");

    /// <summary>相談する人。2 人以上いれば、そのうちの 1 人でよい。</summary>
    public static string People(WishConsultGroup g, IReadOnlyList<string> names, IReadOnlyList<string> shifts)
    {
        string Who(WishConsult.Row r) => $"{names.ElementAtOrDefault(r.Cell.Staff) ?? "?"}さん「{shifts.ElementAtOrDefault(r.Cell.Shift) ?? "?"}」";
        if (g.Rows.Count == 1) return $"相談する希望：{Who(g.Best)}";
        var shown = string.Join("・", g.Rows.Take(Names).Select(r => Who(r) + (r.Hard < r.HardControl ? "" : $" {r.DropPercent}%")));
        return $"どれか1件を相談：{shown}" + (g.Rows.Count > Names ? $"・ほか{g.Rows.Count - Names}件" : "");
    }

    /// <summary>試し終えた（または止めた）あとのまとめ。言うことが無ければ null＝行が言う。</summary>
    public static string? Summary(WishConsultView v)
    {
        if (v.Running || v.Failed) return null;
        if (v.Unsettled) return RestCapText.UnsettledText;
        if (v.Done == 0) return "止めました。まだどの希望も試していません。";
        var groups = Groups(v.Rows).Count;
        if (v.Done < v.Total)
            return $"途中で止めました（{v.Total}件のうち {v.Done}件を試しました）。" + (groups > 0 ? "" : "試した希望は、外してもはっきりとは良くなりませんでした。");
        if (groups == 0) return "どの希望も、1件外すだけでははっきりとは良くなりませんでした。";
        return groups > Show ? $"ほかに{groups - Show}日あります。効き目の大きい順に{Show}日を出しています。" : null;
    }
}
