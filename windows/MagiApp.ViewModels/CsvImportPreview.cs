using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>[Android 3.727.1] 勤務表 CSV（重ね合わせ）を反映する前の確認（Kotlin <c>CsvImportPreview.kt</c>、ユーザー提示のスマホ設計案「読み込み内容を確認」）。</summary>
public static class CsvImportPreview
{
    public const string CsvPreviewTitle = "この内容で取り込みますか？";
    public const string CsvPreviewPartialTitle = "読める部分だけ取り込みますか？";
    public const string CsvPreviewConfirm = "取り込む";
    public const string CsvPreviewCancel = "取り込まない";

    /// <summary>確認の行（確認ダイアログは 3 点まで＝<see cref="CellSheetLogic.ConfirmMaxPoints"/>）: 取り込む人数と変わるセル／必須違反の前後／注意（あれば 1 行にまとめる）。</summary>
    public static IReadOnlyList<string> CsvImportPreviewLines(ScheduleRunResult res, int total, int[][] baseBoard, int hardNow, int? brokenAfter = null)
    {
        var changed = 0;
        for (var i = 0; i < baseBoard.Length; i++)
            for (var j = 0; j < baseBoard[i].Length; j++)
                if (i < res.Schedule.Length && j < res.Schedule[i].Length && res.Schedule[i][j] != baseBoard[i][j]) changed++;
        var notes = new List<string>();
        if (brokenAfter is { } line) notes.Add(CsvPartialImport.PromptText(line));
        else if (CsvSkipNote(res, total) is { } skip) notes.Add(skip);
        notes.AddRange(CsvLostNotes(res, "取り込まない"));
        if (res.UnknownCells > 0) notes.Add($"読めない記号 {res.UnknownCells}セル（{string.Join("・", res.UnknownSymbols)}）は取り込まない");
        if (res.HeaderDateMismatches > 0) notes.Add($"見出しの日付が今の期間と{res.HeaderDateMismatches}列ズレている（列の位置で取り込む）");
        if (res.AmbiguousNames.Count > 0) notes.Add($"同じ名前の職員が複数いる{string.Join("・", res.AmbiguousNames.Select(n => $"{n}さん"))}の行は取り込まない");
        if (res.DuplicateRowNames.Count > 0) notes.Add($"同じ職員の行が複数ある（後の行で上書き）: {string.Join("・", res.DuplicateRowNames)}");
        var lines = new List<string>
        {
            $"{res.Matched}/{total}名の勤務を取り込みます（変わるセル {changed}）",
            $"必須違反：{hardNow} → {res.Report.Hard}",
        };
        if (notes.Count > 0) lines.Add("⚠ " + string.Join("／", notes));
        return lines;
    }

    /// <summary>行が無くて今の値のままになる職員の数（Kotlin <c>csvSkipNote</c>、Android 3.727.171）。「氏名が合わず」と言うのは、当てる先の決まらない氏名の行が CSV にあるときだけ。</summary>
    public static string? CsvSkipNote(ScheduleRunResult res, int total)
    {
        var n = total - res.Matched - res.StaffAfterBlank;
        if (n <= 0) return null;
        return res.UnlistedNames.Count == 0 && res.AmbiguousNames.Count == 0 ? $"{n}名は CSV に行がなく、今の値のまま" : $"{n}名は氏名が合わずスキップ";
    }

    /// <summary>CSV にあるのに取り込まない行と列（空行の後ろ・今のデータにいない人・期間の外、Kotlin <c>csvLostNotes</c>）。
    /// <paramref name="verb"/>＝確認の前は「取り込まない」、後は「取り込みませんでした」。</summary>
    public static IReadOnlyList<string> CsvLostNotes(ScheduleRunResult res, string verb)
    {
        var notes = new List<string>();
        if (res.StaffAfterBlank > 0) notes.Add($"CSV の{res.BlankRow}行目が空行なので、その後ろの{res.StaffAfterBlank}名は{verb}");
        if (res.UnlistedNames.Count > 0)
            notes.Add($"今のデータにいない{string.Join("・", res.UnlistedNames.Take(5).Select(n => $"{n}さん"))}{(res.UnlistedNames.Count > 5 ? $" ほか{res.UnlistedNames.Count - 5}名" : "")}の行は{verb}");
        if (res.CellsBeyondPeriod > 0) notes.Add($"期間の最後の日より後ろの列（{res.CellsBeyondPeriod}セル）は{verb}");
        return notes;
    }

    /// <summary>取込の完了の文の頭（人数まで、Kotlin <c>csvImportDoneHead</c>）。</summary>
    public static string CsvImportDoneHead(ScheduleRunResult res, int total) => "CSV取込完了: " +
        (res.Matched < 1 || res.Matched >= total ? $"{res.Matched}名を更新"
            : $"{res.Matched}/{total}名を更新" + (CsvSkipNote(res, total) is { } skip ? $"（{skip}）" : ""));
}
