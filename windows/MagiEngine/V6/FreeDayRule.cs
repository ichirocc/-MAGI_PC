using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MagiEngine.V6;

/// <summary>
/// [3.727.146] 指定シフト以外の日（族 freeDay、SOFT。Kotlin <c>FreeDayRule.kt</c>）。期間（窓）ごとに、行の中で <see cref="FreeDay.Banned"/> でない
/// シフト（空きセルも含む）の日を数え、必要日数に足りない日数を数える。必要日数は窓の日数で頭打ち。
/// </summary>
public static class FreeDayRule
{
    public static int Deficit(int[] row, FreeDay c)
    {
        int sum = 0;
        var w = c.Wins;
        for (int t = 0; t < w.Length; t += 3)
        {
            int free = 0;
            for (int j = w[t]; j <= w[t + 1]; j++) { int x = row[j]; if (x < 0 || x >= c.Banned.Length || !c.Banned[x]) free++; }
            if (free < w[t + 2]) sum += w[t + 2] - free;
        }
        return sum;
    }

    /// <summary>足りない窓の、指定シフトの日（直す候補のセル）。</summary>
    public static void ViolatingCells(int[] row, FreeDay c, Action<int> output)
    {
        var w = c.Wins;
        for (int t = 0; t < w.Length; t += 3)
        {
            int free = 0;
            for (int j = w[t]; j <= w[t + 1]; j++) { int x = row[j]; if (x < 0 || x >= c.Banned.Length || !c.Banned[x]) free++; }
            if (free < w[t + 2])
                for (int j = w[t]; j <= w[t + 1]; j++) { int x = row[j]; if (x >= 0 && x < c.Banned.Length && c.Banned[x]) output(j); }
        }
    }

    // Kotlin（java.util.regex）の \d・\s は ASCII だけ＝.NET でも ASCII に揃える。
    private static readonly Regex Sep = new("[,、， \t\n\u000B\f\r]+");
    private static readonly Regex MonthDay = new("^([0-9]{1,2})/([0-9]{1,2})$");
    private static readonly Regex WeekN = new("^第([0-9]+)週$");
    private static readonly Regex RangeSep = new("[-〜~～]");

    /// <summary>
    /// 期間の書き方を窓 (開始日, 終了日)（0 始まり・両端含む）へ。区切りはカンマ・読点・空白。
    /// 「毎週」＝月曜始まりの各週（1 週目は 1 日目を含む週）、「第N週」、「D」「D-D」「M/D-M/D」（<c>-</c>・<c>〜</c>・<c>~</c>）。
    /// 同じ窓は 1 つにまとめる。読めない語があれば null。
    /// </summary>
    public static List<int[]>? Windows(string period, string startDate, int t)
    {
        if (t <= 0) return null;
        DateOnly? start = DateOnly.TryParseExact(startDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var sd) ? sd : null;
        int mon0 = start is { } s0 ? ((int)s0.DayOfWeek + 6) % 7 : 0;
        int WeekOf(int j) => (j + mon0) / 7 + 1;
        int weeks = WeekOf(t - 1);
        int[]? Week(int n)
        {
            if (n < 1 || n > weeks) return null;
            int a = Enumerable.Range(0, t).First(j => WeekOf(j) == n);
            int b = Enumerable.Range(0, t).Last(j => WeekOf(j) == n);
            return new[] { a, b };
        }
        int? Day(string str)
        {
            var v = str.Trim();
            var md = MonthDay.Match(v);
            if (md.Success)
            {
                int m = int.Parse(md.Groups[1].Value, CultureInfo.InvariantCulture), dd = int.Parse(md.Groups[2].Value, CultureInfo.InvariantCulture);
                if (start is not { } st) return null;
                for (int j = 0; j < t; j++) { var x = st.AddDays(j); if (x.Month == m && x.Day == dd) return j; }
                return null;
            }
            var d = KotlinInterop.ToIntOrNull(v);
            if (d is null) return null;
            if (start is not { } st2) return d - 1 >= 0 && d - 1 < t ? d - 1 : null;
            for (int j = 0; j < t; j++) if (st2.AddDays(j).Day == d) return j;
            return null;
        }
        var output = new List<int[]>();
        var tokens = Sep.Split(period).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        if (tokens.Count == 0) return null;
        foreach (var raw in tokens)
        {
            var tok = raw.Normalize(NormalizationForm.FormKC);
            if (tok == "毎週") { for (int n = 1; n <= weeks; n++) output.Add(Week(n)!); continue; }
            var wm = WeekN.Match(tok);
            if (wm.Success)
            {
                if (!int.TryParse(wm.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return null;
                var w = Week(n);
                if (w is null) return null;
                output.Add(w);
                continue;
            }
            var parts = RangeSep.Split(tok);
            if (parts.Length < 1 || parts.Length > 2) return null;
            var a = Day(parts[0]);
            if (a is null) return null;
            int? b = parts.Length == 2 ? Day(parts[1]) : a;
            if (b is null || b < a) return null;
            output.Add(new[] { a.Value, b.Value });
        }
        return output.GroupBy(w => w[0] * 1000 + w[1]).Select(g => g.First()).OrderBy(w => w[0] * 1000 + w[1]).ToList();
    }
}
