using MagiEngine.V6;

namespace MagiApp.ViewModels.Tests;

/// <summary>Kotlin <c>Review3705Test</c> の 1 対 1 移植。3.705.0: 今月タブの状態の段（一文・点。主ボタンは 3.727.7 で撤去）と、変更案で直せる必須違反の和集合。</summary>
public class Review3705Test
{
    private static UiState Made(Action<UiState>? edit = null)
    {
        var u = new UiState { Loaded = true, HasResult = true, EngineRan = true, CheckRev = 1, BestHard = 2L, BestSoft = 5L,
            Breakdown = new Dictionary<string, int> { ["c3n"] = 2, ["c1"] = 5 } };
        edit?.Invoke(u);
        return u;
    }

    private static UiState Fresh() => new() { Loaded = true };

    [Fact]
    public void SentenceFollowsBoardStatusDistinctions()
    {
        Assert.Equal("まだ作っていません。", AnalysisTriage.AnalysisSummaryOf(Fresh(), null).Sentence);
        Assert.Equal("勤務表をつくっています。表示は途中の値です。", AnalysisTriage.AnalysisSummaryOf(Made(u => u.Running = true), null).Sentence);
        // 回数をそろえて組み直している間は数え直していない＝押す前の値
        Assert.Equal("回数をそろえて組み直しています。表示は押す前の値です。", AnalysisTriage.AnalysisSummaryOf(Made(u => { u.Running = true; u.Equalizing = true; }), null).Sentence);
        Assert.Equal("組み直しが終わると、問題の一覧を今の勤務表で調べ直します。", AnalysisTriage.AnalysisBuildingNote(Made(u => { u.Running = true; u.Equalizing = true; })));
        Assert.Equal("作成が終わると、問題の一覧を今の勤務表で調べ直します。", AnalysisTriage.AnalysisBuildingNote(Made(u => u.Running = true)));
        Assert.Equal("手で編集した勤務表です（自動作成はまだ）。", AnalysisTriage.AnalysisSummaryOf(Made(u => u.EngineRan = false), null).Sentence);
        Assert.Equal("必須2件 · 要調整5件", AnalysisTriage.AnalysisSummaryOf(Made(), null).Sentence);
        Assert.Equal("必須0件 · 要調整5件",
            AnalysisTriage.AnalysisSummaryOf(Made(u => { u.BestHard = 0L; u.Breakdown = new Dictionary<string, int> { ["c1"] = 5 }; }), null).Sentence);
        Assert.Equal("必須違反も要調整もありません。",
            AnalysisTriage.AnalysisSummaryOf(Made(u => { u.BestHard = 0L; u.BestSoft = 0L; u.Breakdown = new Dictionary<string, int>(); }), null).Sentence);
        // 自動作成のあと手で変えた盤面は、上部の札と同じく「自動作成済み」の側。
        Assert.Equal("必須2件 · 要調整5件", AnalysisTriage.AnalysisSummaryOf(Made(u => { u.EngineRan = false; u.RanBeforeEdit = true; }), null).Sentence);
    }

    [Fact]
    public void AnalysisHasNoPrimaryOfItsOwnButTheFixPoint()
    {
        // [UI-S6] 分析は「次の問題へ」の主を持たない（今月タブの主と重ねない）。直せる数は点として言う。
        Assert.Equal(new[] { "変更案で直せる必須違反 2か所" }, AnalysisTriage.AnalysisSummaryOf(Made(), 2).Points);
        Assert.Empty(AnalysisTriage.AnalysisSummaryOf(Made(), null).Points);
    }

    [Fact]
    public void ThirdPointOnlyWhenEvaluatedAndSearched()
    {
        Assert.Empty(AnalysisTriage.AnalysisSummaryOf(Made(), null).Points);
        Assert.Equal("変更案で直せる必須違反 1か所", AnalysisTriage.AnalysisSummaryOf(Made(), 1).Points[0]);
        Assert.Empty(AnalysisTriage.AnalysisSummaryOf(Made(u => u.CheckRev = 0), 1).Points);
        Assert.Empty(AnalysisTriage.AnalysisSummaryOf(Made(u => u.Running = true), 1).Points);
        Assert.Empty(AnalysisTriage.AnalysisSummaryOf(Fresh(), 1).Points);
    }

    [Fact]
    public void ResolvedUnionCountsEachPlaceOnceAndChecksFreshness()
    {
        IReadOnlyList<FixCell> a = new[] { new FixCell(0, 1, 2) };
        IReadOnlyList<FixCell> b = new[] { new FixCell(1, 1, 0) };
        var k1 = new ViolationKey("c3n", ViolationKey.Kind.Cell, 0, 1);
        var k2 = new ViolationKey("covU", ViolationKey.Kind.Need, 2, 1);
        var union = CellSheetLogic.FixResolvedUnionOf(new[] { a, b }, ops => ReferenceEquals(ops, a) ? new HashSet<ViolationKey> { k1, k2 } : new HashSet<ViolationKey> { k2 });
        Assert.True(union.SetEquals(new[] { k1, k2 }));

        IReadOnlyList<IReadOnlyList<int>> sch = new[] { new[] { 1, 2 }, new[] { 0, 1 } };
        var sugg = new[]
        {
            new FixSuggestion(FixKind.Change, a, "", -1, -1, Array.Empty<(string, int)>()),
            new FixSuggestion(FixKind.Change, b, "", -1, -1, Array.Empty<(string, int)>()),
            new FixSuggestion(FixKind.Change, new[] { new FixCell(0, 0, 0) }, "", 0, -1, Array.Empty<(string, int)>()),
        };
        UiState Ui(Action<UiState>? edit = null) => Made(u =>
        {
            u.Schedule = sch; u.FixSuggestions = sugg; u.FixSearched = true; u.FixResolvedUnion = new FixResolvedUnion(new[] { a, b }, sch, union);
            edit?.Invoke(u);
        });
        Assert.Equal(2, CellSheetLogic.AnalysisFixResolved(Ui()));
        Assert.Null(CellSheetLogic.AnalysisFixResolved(Ui(u => u.FixSearched = false)));   // 未探索なら出さない
        Assert.Null(CellSheetLogic.AnalysisFixResolved(Ui(u => u.Schedule = new[] { new[] { 0, 2 }, new[] { 0, 1 } })));   // 盤面が変わったら出さない
        Assert.Null(CellSheetLogic.AnalysisFixResolved(Ui(u => u.FixSuggestions = sugg.Take(1).ToList())));   // 案が変わったら出さない
    }

    [Fact]
    public void IssueSettingsLabelNamesTheSection()
    {
        Assert.Equal("希望の設定を開く", AnalysisTriage.IssueSettingsLabel(IssueKind.Wish));
        Assert.Equal("必要人数の設定を開く", AnalysisTriage.IssueSettingsLabel(IssueKind.Demand));
        Assert.Equal("回数の設定を開く", AnalysisTriage.IssueSettingsLabel(IssueKind.Range));
        Assert.Equal("並び・期間の制約の設定を開く", AnalysisTriage.IssueSettingsLabel(IssueKind.Constraint));
    }

    private static CoverageShortfall Shortfall(int day, int shift = 0) =>
        new(day, "", shift, "", 2, 1, 1, 3, CoverageVerdict.Fixable, "");
}
