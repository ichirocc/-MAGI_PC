using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>上限超過・下限割れを減らす試算の表示（Kotlin <c>RangeFixView</c>）。欄の意味は <see cref="RestCapView"/> と同じ。</summary>
public sealed record RangeFixView(IReadOnlyList<RangeFixTrial.Row> Rows, int Total, bool Running, bool Stale, bool Failed)
{
    public int Done => Rows.Count;
}

/// <summary>「上限超過・下限割れを減らすと」の文（Kotlin <c>RangeFixText.kt</c>）。</summary>
public static class RangeFixText
{
    public const string Title = "上限超過・下限割れを減らすと";
    public const string Footer = "勤務表は自動では変えません。必須違反の件数が増える減らし方は出しません。出るのは時間内に見つけた中でいちばん軽い減らし方で、もっと軽いものが残っていることがあります。";
    public const string Apply = "この表にする";
    /// <summary>最初に出す行の数。残りは押すと出る。</summary>
    public const int Show = 3;

    public static string Intro(int n) =>
        $"回数が個人の上限・下限から外れている所が {n}か所あります。1か所ずつ1回以上減らして組み直し、代わりに何が悪くなるかを調べます（最大で約{n * RangeFixTrial.PerSpotMs / 1000}秒）。";

    public static string Progress(RangeFixView v) => $"試しています… {v.Done}/{v.Total}か所";

    public static string More(int n) => $"ほかの {n}か所も見る";

    /// <summary>見つかった案を、必須違反が減るもの、要調整の重みが軽いものの順に。</summary>
    public static IReadOnlyList<RangeFixTrial.Row> Found(RangeFixView v) =>
        v.Rows.Where(r => r.Fix is not null).OrderByDescending(r => r.Fix!.HardDown).ThenBy(r => r.Fix!.After).ToList();

    private static string At(IReadOnlyList<string> names, int i) => i >= 0 && i < names.Count ? names[i] : "?";

    public static string Who(RangeFixTrial.Spot s, IReadOnlyList<string> staff, IReadOnlyList<string> shifts) => $"{At(staff, s.Staff)}さん {At(shifts, s.Shift)}";

    public static string RowHead(RangeFixTrial.Row r, IReadOnlyList<string> staff, IReadOnlyList<string> shifts) =>
        $"{Who(r.Spot, staff, shifts)}：{r.Spot.Count}回→{r.Fix!.Count}回（{(r.Spot.Over ? "上限" : "下限")}{r.Spot.Bound}回）";

    public static string RowDetail(RangeFixTrial.Fix f, Func<string, string> labelOf)
    {
        var lines = new List<string>();
        if (f.HardDown > 0) lines.Add($"必須違反が{f.HardDown}件減る");
        lines.Add(AllHandsText.CostLine(f.Before, f.After));
        if (AllHandsText.GrowLine(f.Diff, labelOf) is { } grow) lines.Add(grow);
        lines.Add($"変わるマス {f.Changed}");
        return string.Join("\n", lines);
    }

    public static string ConfirmTitle(RangeFixTrial.Row r, IReadOnlyList<string> staff, IReadOnlyList<string> shifts) => $"{Who(r.Spot, staff, shifts)}を{r.Fix!.Count}回にしますか？";

    public static string ConfirmText(RangeFixTrial.Fix f, Func<string, string> labelOf) => RowDetail(f, labelOf) + "\n「元に戻す」で取り消せます。";

    /// <summary>試し終えた（または止めた）あとのまとめ。言うことが無ければ null＝行が言う。</summary>
    public static string? Summary(RangeFixView v, IReadOnlyList<string> staff, IReadOnlyList<string> shifts)
    {
        if (v.Running || v.Failed) return null;
        if (v.Done == 0) return "止めました。まだどこも試していません。";
        var lines = new List<string>();
        if (v.Done < v.Total) lines.Add($"途中で止めました（{v.Total}か所のうち {v.Done}か所を試しました）。");
        var none = v.Rows.Where(r => r.Fix is null).ToList();
        if (none.Count > 0) lines.Add("減らし方が見つからなかった所：" + string.Join("、", none.Select(r => Who(r.Spot, staff, shifts))));
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }
}
