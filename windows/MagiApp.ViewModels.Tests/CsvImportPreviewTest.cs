using MagiEngine.V6;

namespace MagiApp.ViewModels.Tests;

/// <summary>Kotlin <c>CsvImportPreviewTest</c>（3.727.1）の 1 対 1 移植。勤務表 CSV を反映する前の確認: 3 点以内で、人数・変わるセル・必須の前後・注意を出す。</summary>
public class CsvImportPreviewTest
{
    private static readonly int[][] Base = { new[] { 0, 1 }, new[] { 1, 1 }, new[] { 0, 0 } };
    private static ViolationReport Rep(int hard) => new(new Dictionary<string, string>(), new Dictionary<string, string>(), new Dictionary<string, string>(),
        new Dictionary<string, int>(), hard, hard, 0, 0.0);

    [Fact]
    public void CleanImportHasTwoPoints()
    {
        var res = new ScheduleRunResult(new[] { new[] { 1, 1 }, new[] { 1, 1 }, new[] { 0, 2 } }, Rep(0), Matched: 3);
        Assert.Equal(new[] { "3/3名の勤務を取り込みます（変わるセル 2）", "必須違反：2 → 0" }, CsvImportPreview.CsvImportPreviewLines(res, 3, Base, 2));
    }

    /// <summary>引用符が閉じていない CSV は、読めない所からの注意を同じ確認の中で言う（人数の差を氏名の違いや行の欠けとは言わない）。</summary>
    [Fact]
    public void BrokenQuoteIsToldInTheSameConfirmation()
    {
        var res = new ScheduleRunResult(Base, Rep(0), Matched: 1);
        Assert.Equal("⚠ CSV の4行目より後ろは、引用符が閉じていないため読めない", CsvImportPreview.CsvImportPreviewLines(res, 3, Base, 0, brokenAfter: 4)[2]);
    }

    [Fact]
    public void WarningsFoldIntoOneLineAndStayWithinTheDialogLimit()
    {
        var res = new ScheduleRunResult(Base, Rep(1), Matched: 1, UnknownCells: 2, UnknownSymbols: new[] { "X" }, HeaderDateMismatches: 1,
            AmbiguousNames: new[] { "佐藤" }, DuplicateRowNames: new[] { "鈴木" });
        var lines = CsvImportPreview.CsvImportPreviewLines(res, 3, Base, 1);
        Assert.True(lines.Count <= CellSheetLogic.ConfirmMaxPoints);
        Assert.Equal("1/3名の勤務を取り込みます（変わるセル 0）", lines[0]);
        Assert.StartsWith("⚠ 2名は氏名が合わずスキップ／読めない記号 2セル（X）", lines[2]);
        Assert.Contains("佐藤さん", lines[2]);
        Assert.Contains("鈴木", lines[2]);
    }

    /// <summary>名前の違いと言うのは、当てる先の決まらない氏名の行が CSV にあるときだけ。行が無いだけの人は、行が無いと言う。</summary>
    [Fact]
    public void StaffWithoutARowAreNotCalledANameMismatch()
    {
        var res = new ScheduleRunResult(Base, Rep(0), Matched: 1);
        Assert.Equal("⚠ 2名は CSV に行がなく、今の値のまま", CsvImportPreview.CsvImportPreviewLines(res, 3, Base, 0)[2]);
        Assert.Equal("CSV取込完了: 1/3名を更新（2名は CSV に行がなく、今の値のまま）", CsvImportPreview.CsvImportDoneHead(res, 3));
        Assert.Equal("CSV取込完了: 1/3名を更新（2名は氏名が合わずスキップ）", CsvImportPreview.CsvImportDoneHead(res with { UnlistedNames = new[] { "水木 花子" } }, 3));
        Assert.Equal("CSV取込完了: 3名を更新", CsvImportPreview.CsvImportDoneHead(res with { Matched = 3 }, 3));
    }

    /// <summary>CSV にあるのに取り込まない行と列は、確認でも完了の知らせでも名前と数を言う。</summary>
    [Fact]
    public void RowsAndColumnsThatAreLeftOutAreNamed()
    {
        var res = new ScheduleRunResult(Base, Rep(0), Matched: 3) { UnlistedNames = new[] { "水木 花子" }, CellsBeyondPeriod = 3 };
        Assert.Equal("⚠ 今のデータにいない水木 花子さんの行は取り込まない／期間の最後の日より後ろの列（3セル）は取り込まない", CsvImportPreview.CsvImportPreviewLines(res, 3, Base, 0)[2]);
        Assert.Equal(new[] { "今のデータにいない水木 花子さんの行は取り込みませんでした", "期間の最後の日より後ろの列（3セル）は取り込みませんでした" },
            CsvImportPreview.CsvLostNotes(res, "取り込みませんでした"));
        // 空行の後ろの人は「氏名が合わず」にも「行がない」にも数えない
        var cut = new ScheduleRunResult(Base, Rep(0), Matched: 1) { BlankRow = 3, StaffAfterBlank = 2 };
        Assert.Equal("⚠ CSV の3行目が空行なので、その後ろの2名は取り込まない", CsvImportPreview.CsvImportPreviewLines(cut, 3, Base, 0)[2]);
        Assert.Equal("CSV取込完了: 1/3名を更新", CsvImportPreview.CsvImportDoneHead(cut, 3));
        var many = new ScheduleRunResult(Base, Rep(0), Matched: 3) { UnlistedNames = Enumerable.Range(1, 7).Select(i => $"テスト{i}").ToArray() };
        Assert.Contains("テスト5さん ほか2名の行", CsvImportPreview.CsvLostNotes(many, "取り込まない")[0]);
    }
}
