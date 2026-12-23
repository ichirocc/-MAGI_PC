using System.Text;
using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// [フェーズ7ピース10] Kotlin原本 <c>ScheduleCsvBridge</c>（<c>ScheduleCsvBridge.kt</c> 326〜415行）の移植。
///
/// 勤務表グリッド全体の CSV 往復（出力＝<see cref="Build"/>、取込＝<see cref="Parse"/>）。
/// </summary>
public static class ScheduleCsvBridge
{
    /// <summary>読めない記号の見本（12 字で切る、Kotlin <c>symSample</c>）。引用符で数千字を飲み込んだセルが、そのまま画面の文と操作ログへ流れないようにする。</summary>
    private static string SymSample(string s) => s.Length > 12 ? s[..12] + "…" : s;

    public static string Build(MagiState state, int[][] schedule)
    {
        var p = new Problem(state);
        var s = ScheduleUtil.NormalizeSchedule(schedule, p);
        var outSb = new StringBuilder();
        var header = new List<string> { "スタッフ \\ 日付" };
        // [移植メモ] formatDay(MirrorCore.kt) と dayLabel(V6PortAnalyzer.kt) は Kotlin原本でも別名の
        //   同一計算（"M/D(曜)"、曜日文字の実装経路が違うだけで出力は常に一致）。C#側は
        //   V6PortAnalyzer.DayLabel(internal・アセンブリ内可視)を再利用し、重複実装を持たない。
        for (var j = 0; j < p.T; j++) header.Add(V6PortAnalyzer.DayLabel(state.StartDate, j));
        CsvUtil.AppendCsvRow(outSb, header);

        for (var i = 0; i < p.S; i++)
        {
            var line = new List<string> { state.StaffList[i].Name };
            for (var j = 0; j < p.T; j++)
            {
                var k = s[i][j];
                var symbol = k >= 0 && k < state.Shifts.Count ? state.Shifts[k].Kigou : "";
                line.Add(symbol);
            }
            CsvUtil.AppendCsvRow(outSb, line);
        }

        CsvUtil.AppendCsvRow(outSb, new List<string>());
        var sumHeader = new List<string> { "集計" };
        foreach (var shift in state.Shifts) sumHeader.Add(shift.Kigou);
        CsvUtil.AppendCsvRow(outSb, sumHeader);

        var counts = ScheduleUtil.CountMatrix(p, s);
        for (var i = 0; i < p.S; i++)
        {
            var row = new List<string> { state.StaffList[i].Name };
            for (var k = 0; k < p.K; k++) row.Add(counts[i][k].ToString());
            CsvUtil.AppendCsvRow(outSb, row);
        }
        return outSb.ToString();
    }

    /// <summary>勤務表CSVのヘッダ行か: 先頭セルが「スタッフ」等を含むか、2 列目以降の非空セルがすべて日付列（数字・日付書式）。</summary>
    private static bool LooksLikeHeaderRow(IReadOnlyList<string> row)
    {
        var head = row.Count > 0 ? row[0].Trim() : "";
        if (head.Contains("スタッフ") || head.Contains("日付") || head.Contains("氏名")) return true;
        var rest = row.Skip(1).Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        return rest.Count > 0 && rest.All(c => c.All(ch => char.IsDigit(ch) || ch == '/' || ch == '-' || ch == '.'));
    }

    private static readonly System.Text.RegularExpressions.Regex HeaderDateCellRe =
        new(@"^\d{1,2}/\d{1,2}\([月火水木金土日]\)$");

    public static ScheduleRunResult Parse(string text, MagiState state, int[][] baseSchedule)
    {
        // [3.413.0/I-08] 引用符が閉じないCSVは残りの行が丸ごと消える。ここは null を返せないので、
        //   旗（UnclosedQuote）を立てて返し、呼出側（CsvPartialImport.Judge）が読めた範囲だけ取り込むか断るかを決める。
        var parsedAll = CsvUtil.ParseCsvFull(text);
        var rows = parsedAll.Rows;
        var p = new Problem(state);
        var schedule = ScheduleUtil.NormalizeSchedule(baseSchedule, p);
        // [P1修正/レビュー指摘] 重複した氏名/記号は「最初の1件」に解決する（Problem.ShiftIdxOf=IndexOfFirst と同じ）。
        //   旧: 後勝ちで、制約評価(最初)とCSV取込(最後)が同じ記号を別シフトとして扱っていた。
        var nameToI = CsvUtil.FirstWinsMap(state.StaffList.Count, i => CsvUtil.NameMatchKey(state.StaffList[i].Name));
        var kigouToK = CsvUtil.FirstWinsMap(state.Shifts.Count, i => state.Shifts[i].Kigou.Trim());
        // 同じ照合キーの職員が2人以上いる名前は、どの職員の行か決められない＝取り込まない（先勝ちだと後の職員の行が前の職員を上書きする）。
        var ambiguousKeys = state.StaffList.GroupBy(s => CsvUtil.NameMatchKey(s.Name)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var ambiguousNames = new List<string>();
        var duplicateRowNames = new List<string>();
        var unlistedNames = new List<string>();
        var cellsBeyondPeriod = 0;
        // [Android 3.475.0 同期/論理監査] 一致は**職員単位**で数える（旧: 行単位＝同じ職員の行が2つあると 2 と
        //   数え、欠けている職員がいても「全員更新」に見えた。値は後勝ちで前の行が黙って上書きされる）。
        var matchedStaff = new HashSet<int>();
        // [3.410.0/I-01] 未知記号を数える（旧: 黙って読み飛ばしていた）。
        // [監査再検証で判明した再発] 下の OrderByDescending は安定ソートだが、素の Dictionary は
        //   列挙順を契約保証しない（現CoreCLR実装が挿入順を保つのは実装詳細）ため、件数が同点の
        //   未知記号の並び順（=どれを先に見せるか）が「ファイル中の初出順」というKotlin原本
        //   （LinkedHashMap）の契約を満たせなくなる。CsvUtil.OrderedCounter で明示的に保証する。
        var unknown = new CsvUtil.OrderedCounter();
        // [Android 3.475.0 同期] 先頭行はヘッダ「スタッフ \ 日付,…」のときだけ飛ばす（旧: 無条件に rr=1 で、
        //   ヘッダ無しCSVの先頭職員が黙って落ち「氏名不一致でスキップ」と誤案内していた）。判定は
        //   「先頭セルが職員名に解決しない」＝CsvBody() と同じ考え方。
        // [Android 3.509.1] 先頭が職員名に解決しないだけでは飛ばさない。ヘッダ「スタッフ \ 日付」か 2 列目以降が日付列のときだけ。
        var rr = rows.Count > 0 && !nameToI.ContainsKey(CsvUtil.NameMatchKey(rows[0].Count > 0 ? rows[0][0] : "")) && LooksLikeHeaderRow(rows[0]) ? 1 : 0;
        // [Android 3.592.0 同期] ヘッダが Build() の実日付形式(M/D(曜))のときだけ、現在の期間と列位置で突き合わせる。
        //   数字のみの日番号ヘッダ（位置指定・日付なしCSV）は対象外。
        var headerDateMismatches = 0;
        if (rr == 1)
        {
            for (var hj = 0; hj < Math.Min(p.T, rows[0].Count - 1); hj++)
            {
                var cell = (hj + 1 < rows[0].Count ? rows[0][hj + 1] : "").Trim();
                if (HeaderDateCellRe.IsMatch(cell) && cell != ScheduleUtil.FormatDay(state.StartDate, hj)) headerDateMismatches++;
            }
        }
        while (rr < rows.Count)
        {
            var r = rows[rr];
            // Build() は勤務表の後に「空行＋『集計』ヘッダ＋職員名で始まる回数行」を出力する。ここで終端しないと
            // 回数行が名前一致で再取込され matched が二重化し、シフト記号が数値の場合は回数値が記号解決して勤務表を破壊する。
            if (r.Count == 0 || r.All(c => string.IsNullOrWhiteSpace(c))) break;
            if (r[0].Trim() == "集計") break;
            if (r[0].Trim().Length != 0)
            {
                var key = CsvUtil.NameMatchKey(r[0]);
                if (ambiguousKeys.Contains(key))
                {
                    if (!ambiguousNames.Contains(r[0].Trim())) ambiguousNames.Add(r[0].Trim());
                }
                else if (nameToI.TryGetValue(key, out var staffIndex))
                {
                    if (!matchedStaff.Add(staffIndex) && !duplicateRowNames.Contains(state.StaffList[staffIndex].Name))
                        duplicateRowNames.Add(state.StaffList[staffIndex].Name);
                    var last = Math.Min(p.T, r.Count - 1);
                    var j = 0;
                    while (j < last)
                    {
                        var sym = r[j + 1].Trim();
                        // 空欄は今の値のまま（記号が空のシフトを持つ読込データでも、空欄をそのシフトにしない、Android 3.727.171）。
                        if (sym.Length != 0)
                        {
                            if (kigouToK.TryGetValue(sym, out var k)) schedule[staffIndex][j] = k;
                            else unknown.Increment(sym);
                        }
                        j++;
                    }
                    cellsBeyondPeriod += r.Skip(p.T + 1).Count(c => !string.IsNullOrWhiteSpace(c) && kigouToK.ContainsKey(c.Trim()));
                }
                else
                {
                    // 曜日の行・人数の行・注記は数えない＝中身の半分以上がシフトの記号の行だけ
                    var cells = r.Skip(1).Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
                    if (cells.Count > 0 && cells.Count(c => kigouToK.ContainsKey(c.Trim())) * 2 >= cells.Count && !unlistedNames.Contains(r[0].Trim()))
                        unlistedNames.Add(r[0].Trim());
                }
            }
            rr++;
        }
        // 途中の空行で終えたとき、その後ろにだけ行がある職員（『集計』から先は回数の表なので見ない）
        static string Head(IReadOnlyList<string> row) => row.Count > 0 ? row[0] : "";
        var behind = rr < rows.Count && rows[rr].All(string.IsNullOrWhiteSpace)
            ? rows.Skip(rr + 1).TakeWhile(x => Head(x).Trim() != "集計")
                .Select(x => nameToI.TryGetValue(CsvUtil.NameMatchKey(Head(x)), out var i) ? i : -1)
                .Where(i => i >= 0 && !matchedStaff.Contains(i)).Distinct().Count()
            : 0;
        var report = UnifiedViolationChecker.Check(state, schedule);
        var matched = matchedStaff.Count;
        var unknownTotal = unknown.Values.Sum();
        var unknownTop = unknown.OrderByDescending(kv => kv.Value).Take(5)
            .Select(kv => $"{SymSample(kv.Key)}({kv.Value})").ToList();
        var message = $"CSV取込: staff一致 {matched}名" +
            (unknownTotal > 0 ? $" / 読めない記号 {unknownTotal}セル: {string.Join("・", unknownTop)}" : "");
        var log = new MirrorLog(tag: "CSVImport", message: message);
        var logs = new List<MirrorLog> { log };
        logs.AddRange(report.Logs);
        return new ScheduleRunResult(
            schedule, report with { Logs = logs }, Matched: matched,
            UnknownCells: unknownTotal, UnknownSymbols: unknownTop,
            UnclosedQuote: parsedAll.UnclosedQuote,
            AmbiguousNames: ambiguousNames, DuplicateRowNames: duplicateRowNames,
            HeaderDateMismatches: headerDateMismatches,
            UnlistedNames: unlistedNames,
            BlankRow: behind > 0 ? rr + 1 : 0, StaffAfterBlank: behind,
            CellsBeyondPeriod: cellsBeyondPeriod);
    }

    /// <summary>同名の職員が複数いて取り込まなかった氏名の案内（画面とログで同じ文言）。</summary>
    public static string AmbiguousText(IEnumerable<string> names) =>
        $"同じ名前の職員が複数いるため、{string.Join("・", names.Select(n => $"{n}さん"))}の行は取り込みませんでした";
}
