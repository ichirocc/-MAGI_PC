namespace MagiApp.ViewModels;

/// <summary>希望・割当の一括操作（曜日か期間全体 × 全職員か選んだ職員）の対象と文。Kotlin <c>BulkSheet</c>（MagiScheduleViews.kt）の計算の部分。</summary>
public static class WishBulk
{
    public const string Title = "希望・割当の一括操作";
    public static readonly IReadOnlyList<string> Kinds = new[] { "希望", "割当" };
    public static readonly IReadOnlyList<string> Weekdays = new[] { "月", "火", "水", "木", "金", "土", "日" };

    /// <summary>対象の日（0 始まり）。<paramref name="weekdays"/> は月曜＝0、null＝期間全体。</summary>
    public static IReadOnlyList<int> TargetDays(string startDate, int days, IReadOnlyCollection<int>? weekdays)
    {
        var all = Enumerable.Range(0, Math.Max(0, days));
        if (weekdays is null) return all.ToList();
        // 開始日が読めないときは月曜始まりとみなす（Kotlin startDowMonFirst と同じ）。
        var dow0 = DateOnly.TryParseExact(startDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var d) ? ((int)d.DayOfWeek + 6) % 7 : 0;
        return all.Where(j => weekdays.Contains((dow0 + j) % 7)).ToList();
    }

    public static string DaysText(string startDate, IReadOnlyList<int> days, bool wholePeriod) =>
        days.Count == 0 ? ""
        : wholePeriod ? DayText.Range(startDate, days[0], days[^1])
        : string.Join("・", days.Select(d => DayText.Short(startDate, d)));

    /// <summary>消える希望の件数。期間全体×全職員は「希望をすべて削除」と同じ動き（期間の外の希望も消える）なので全件を数える。</summary>
    public static int ClearCount(IReadOnlyDictionary<string, int> wishes, IReadOnlyCollection<int>? staff, IReadOnlyList<int> days, bool wholePeriod)
    {
        if (wholePeriod && staff is null) return wishes.Count;
        var set = days.ToHashSet();
        return wishes.Keys.Count(key =>
        {
            var p = key.Split(',');
            return p.Length == 2 && int.TryParse(p[0], out var i) && int.TryParse(p[1], out var j) && set.Contains(j) && (staff is null || staff.Contains(i));
        });
    }

    /// <summary>入れる前に見せる対象の行。<paramref name="skipped"/>＝選んだシフトを担当できないので外した人数。</summary>
    public static string TargetLine(string startDate, bool assign, int eligible, int skipped, IReadOnlyList<int> days, bool wholePeriod)
    {
        var span = DaysText(startDate, days, wholePeriod);
        return $"対象 {eligible}名 × {days.Count}日 = {eligible * days.Count}{(assign ? "マス" : "件")}" + (span.Length > 0 ? $"（{span}）" : "") +
            (skipped > 0 ? $"（担当外 {skipped}名は対象外）" : "") + $"。既存の{(assign ? "割当" : "希望")}は上書きします。元に戻すで取り消せます。";
    }

    public static string ClearConfirmText(string startDate, string who, IReadOnlyList<int> days, bool wholePeriod, bool everyone)
    {
        const string tail = "割当には影響しません。元に戻すで復元できます。";
        if (everyone && wholePeriod) return "登録済みの希望をすべて消します。" + tail;
        return $"{who}・{(wholePeriod ? "期間全体" : $"選んだ曜日 {days.Count}日")}（{DaysText(startDate, days, wholePeriod)}）の希望を消します。{tail}";
    }
}
