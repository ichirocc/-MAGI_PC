namespace MagiApp.ViewModels;

/// <summary>希望の一括操作（曜日か期間全体 × 全職員か 1 人）の対象と文。Kotlin <c>WishBulkSheet</c>（MagiScheduleViews.kt）の計算の部分。</summary>
public static class WishBulk
{
    public static readonly IReadOnlyList<string> Weekdays = new[] { "月", "火", "水", "木", "金", "土", "日" };

    /// <summary>対象の日（0 始まり）。<paramref name="weekday"/> は月曜＝0、null＝期間全体。</summary>
    public static IReadOnlyList<int> TargetDays(string startDate, int days, int? weekday)
    {
        var all = Enumerable.Range(0, Math.Max(0, days));
        if (weekday is not { } w) return all.ToList();
        // 開始日が読めないときは月曜始まりとみなす（Kotlin startDowMonFirst と同じ）。
        var dow0 = DateOnly.TryParseExact(startDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var d) ? ((int)d.DayOfWeek + 6) % 7 : 0;
        return all.Where(j => (dow0 + j) % 7 == w).ToList();
    }

    public static string DaysText(string startDate, IReadOnlyList<int> days, bool wholePeriod) =>
        days.Count == 0 ? ""
        : wholePeriod ? DayText.Range(startDate, days[0], days[^1])
        : string.Join("・", days.Select(d => DayText.Short(startDate, d)));

    public static string RangeLine(string startDate, IReadOnlyList<int> days, bool wholePeriod) =>
        $"対象 {days.Count}日" + (days.Count == 0 ? "" : $"（{DaysText(startDate, days, wholePeriod)}）") + "。既存の希望は上書きします。";

    /// <summary>消える希望の件数。期間全体×全職員は「希望をすべて削除」と同じ動き（期間の外の希望も消える）なので全件を数える。</summary>
    public static int ClearCount(IReadOnlyDictionary<string, int> wishes, int? staff, IReadOnlyList<int> days, bool wholePeriod)
    {
        if (wholePeriod && staff is null) return wishes.Count;
        var set = days.ToHashSet();
        return wishes.Keys.Count(key =>
        {
            var p = key.Split(',');
            return p.Length == 2 && int.TryParse(p[0], out var i) && int.TryParse(p[1], out var j) && set.Contains(j) && (staff is null || i == staff);
        });
    }

    /// <summary>全職員へ入れるときの人数の行。担当できない職員には入れない（<see cref="MagiViewModel.SetWishesForDays"/> と同じ判定）。</summary>
    public static string EligibleLine(int eligible, int staffCount, int dayCount) =>
        $"{eligible}名 × {dayCount}日 = {eligible * dayCount}件" + (eligible < staffCount ? $"（担当外 {staffCount - eligible}名は対象外）" : "");

    public static string ClearConfirmText(string startDate, string? staffName, IReadOnlyList<int> days, int? weekday)
    {
        const string tail = "割当には影響しません。元に戻すで復元できます。";
        if (staffName is null && weekday is null) return "登録済みの希望をすべて消します。" + tail;
        var who = staffName is null ? "全職員" : $"{staffName}さん";
        var span = weekday is { } w ? $"{Weekdays[w]}曜日 {days.Count}日" : "期間全体";
        return $"{who}・{span}（{DaysText(startDate, days, weekday is null)}）の希望を消します。{tail}";
    }
}
