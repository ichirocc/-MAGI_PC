using System.Text.RegularExpressions;
using MagiEngine.V6;

namespace MagiApp.ViewModels.Tests;

/// <summary>
/// 塞がっている禁止の並びの書き方（<c>ForbiddenWallTextTest.kt</c> の写し）。「変えないかぎり崩せない」は証明済み（全部のマスが希望か手の固定）だけで、
/// それ以外は「試した手では」。
/// </summary>
public class ForbiddenWallTextTest
{
    private static ForbiddenRunDiag Run(int staff, params ForbiddenCellEscape[] escapes) => new(
        staff, $"職員{staff}", 0, "Dﾃ→Aｱ",
        escapes.Select((e, d) => new ForbiddenRunCell(d, $"8/{d + 1}", "Dﾃ", e, "")).ToList(), "");
    private static ForbiddenRunDiagnosis Diag(params ForbiddenRunDiag[] runs) => new(runs.Length, runs);
    private static readonly ForbiddenRunDiag Pinned = Run(0, ForbiddenCellEscape.Pinned, ForbiddenCellEscape.Pinned);
    private static readonly ForbiddenRunDiag Tried = Run(1, ForbiddenCellEscape.Pinned, ForbiddenCellEscape.Blocked);
    private static readonly ForbiddenRunDiag Free = Run(2, ForbiddenCellEscape.Free, ForbiddenCellEscape.Pinned);

    [Fact]
    public void OnlyAPinnedWallIsCalledUnbreakable()
    {
        Assert.Equal("残り 1 件は全て塞がっています。希望か手の固定を変えないかぎり崩せません。", CellSheetLogic.ForbiddenHeadline(Diag(Pinned)));
        Assert.Equal("残り 1 件は、試した手では崩せませんでした（崩せないと決まったわけではありません）。", CellSheetLogic.ForbiddenHeadline(Diag(Tried)));
        Assert.Equal("残り 3 件のうち、1 件は希望か手の固定を変えないかぎり崩せません。ほかの 2 件は、試した手では崩せませんでした。",
            CellSheetLogic.ForbiddenHeadline(Diag(Pinned, Tried, Tried with { StaffIndex = 3 })));
        Assert.Equal("残り 2 件。崩す手が残っている並びがあります。", CellSheetLogic.ForbiddenHeadline(Diag(Tried, Free)));
        Assert.StartsWith("希望と手の固定がこのままなら、この並びを禁止するかぎり", CellSheetLogic.ForbiddenWallNote(proven: true));
        Assert.StartsWith("試した手では", CellSheetLogic.ForbiddenWallNote(proven: false));
    }

    [Fact]
    public void AnalysisDetailFollowsTheSameRule()
    {
        static string Detail(ForbiddenRunDiagnosis d) => AnalysisTriage.Build(new UiState
        {
            Breakdown = new Dictionary<string, int> { ["c3n"] = d.TotalRuns }, HasResult = true, EngineRan = true, ForbiddenDiag = d,
        }, f => f == "c3n" ? "禁止の並び" : f).Blockers.Single(b => b.Label == "禁止の並び").Detail;
        Assert.StartsWith("希望か手の固定を変えないかぎり崩せません（1件すべて）。", Detail(Diag(Pinned)));
        Assert.StartsWith("試した手では崩せませんでした（1件すべて）。", Detail(Diag(Tried)));
        Assert.StartsWith("1 件は希望か手の固定を変えないかぎり崩せません。ほかの 1 件は、試した手では崩せませんでした。", Detail(Diag(Pinned, Tried)));
        Assert.Contains("は、試した手では崩せませんでした。", Detail(Diag(Tried, Free)));
        Assert.Contains("は、希望か手の固定を変えないかぎり崩せません。", Detail(Diag(Pinned, Free)));
        // 「変更案を探す」に出ない手しか無ければ、作り直しを案内する。
        var remake = Run(4, ForbiddenCellEscape.Pinned, ForbiddenCellEscape.Remake) with { Hint = V6PortAnalyzer.ForbiddenRemakeHint };
        Assert.Equal("崩す手が残っています。もう一度つくると直る場合があります。", Detail(Diag(remake)));
        Assert.Equal("崩す手が残っています。下の行から直し方を探せます。", Detail(Diag(remake, Free)));
    }

    /// <summary>直す場所は壁の中身に合わせる。希望と手の固定だけの壁に「担当を見直す」と言わない。</summary>
    [Fact]
    public void TheFixFollowsWhatHoldsTheWall()
    {
        static string Detail(ForbiddenRunDiagnosis d) => AnalysisTriage.Build(new UiState
        {
            Breakdown = new Dictionary<string, int> { ["c3n"] = d.TotalRuns }, HasResult = true, EngineRan = true, ForbiddenDiag = d,
        }, f => f == "c3n" ? "禁止の並び" : f).Blockers.Single(b => b.Label == "禁止の並び").Detail;
        static ForbiddenRunDiag ByHand(ForbiddenRunDiag run, params int[] days) =>
            run with { Cells = run.Cells.Select(c => days.Contains(c.DayIndex) ? c with { ByHand = true } : c).ToList() };
        Assert.EndsWith("崩せません（1件すべて）。希望（条件タブ＞月次条件）を調整してください。", Detail(Diag(Pinned)));
        Assert.EndsWith("崩せません（1件すべて）。勤務表で手の固定を外してください。", Detail(Diag(ByHand(Pinned, 0, 1))));
        Assert.EndsWith("崩せません（1件すべて）。希望（条件タブ＞月次条件）を調整するか、勤務表で手の固定を外してください。", Detail(Diag(ByHand(Pinned, 1))));
        // 希望と手の固定が同じマスに重なっていたら、片方だけでは動かない。
        var both = Pinned with { Cells = Pinned.Cells.Select(c => c with { ByHand = true, AlsoWish = true }).ToList() };
        Assert.EndsWith("崩せません（1件すべて）。勤務表で手の固定を外し、希望（条件タブ＞月次条件）も調整してください。", Detail(Diag(both)));
        // 直し方の違う並びが混ざったら、全部に効く直し方を言う。
        ForbiddenRunDiag hand = ByHand(Pinned, 0, 1), either = ByHand(Pinned, 1);
        Assert.EndsWith("件すべて）。希望（条件タブ＞月次条件）を調整してください。", Detail(Diag(Pinned, either)));
        Assert.EndsWith("件すべて）。勤務表で手の固定を外してください。", Detail(Diag(either, hand)));
        foreach (var other in new[] { Pinned, hand, either })
            Assert.EndsWith("件すべて）。勤務表で手の固定を外し、希望（条件タブ＞月次条件）も調整してください。", Detail(Diag(other, both)));
        Assert.EndsWith("件すべて）。勤務表で手の固定を外し、希望（条件タブ＞月次条件）も調整してください。", Detail(Diag(Pinned, hand)));
        Assert.Contains("担当（条件タブ＞担当できるシフト）", Detail(Diag(Pinned, Tried)));
        // 1 か所外すだけでは崩せない並びは担当も案内する。希望の無い並びに「希望を見直す」とは言わない。
        static ForbiddenRunDiag Stuck(ForbiddenRunDiag run) => run with { Cells = run.Cells.Select(c => c with { Stuck = true }).ToList() };
        Assert.EndsWith("件すべて）。希望（条件タブ＞月次条件）か担当（条件タブ＞担当できるシフト）を見直してください。", Detail(Diag(Stuck(Pinned))));
        Assert.EndsWith("件すべて）。手の固定（勤務表）か担当（条件タブ＞担当できるシフト）を見直してください。", Detail(Diag(Stuck(hand))));
        Assert.EndsWith("件すべて）。希望（条件タブ＞月次条件）か手の固定（勤務表）か担当（条件タブ＞担当できるシフト）を見直してください。", Detail(Diag(Stuck(either))));
        Assert.Equal("「Dﾃ→Aｱ」の禁止を全員について外します（崩す手が見つからない並び 2件）。元に戻せます。", CellSheetLogic.ForbiddenRelaxText("Dﾃ→Aｱ", 2));
    }

    [Fact]
    public void CheckLineCountsOnlyTheWallsThatWereAsked()
    {
        ForbiddenRunDiag a = Run(3, ForbiddenCellEscape.Blocked), b = Run(4, ForbiddenCellEscape.Blocked), c = Run(5, ForbiddenCellEscape.Blocked);
        var before = Diag(Pinned, a, b, c, Free);
        var after = Diag(Pinned, a with { OneMove = true }, b with { OneMove = false }, c, Free);
        var line = CellSheetLogic.ForbiddenWallCheckLine(before, after, 1_240L);
        Assert.Equal("崩す手を探した禁止の並び 3件: 変更案で崩せる 1件・見つからず 1件・時間切れ 1件（1.2秒）", line);
        Assert.DoesNotMatch(new Regex("[A-Za-z]"), line);   // 内部の語を出さない
    }
}
