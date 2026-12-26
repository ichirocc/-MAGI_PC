namespace MagiApp.ViewModels.Tests;

/// <summary>
/// Kotlin <c>Review3707Test</c> の 1 対 1 移植。3.707.0: 条件タブ① 月次条件の見出しカード・希望の行の数え方（人）・ぶつかっている希望の要約（W-1）。
/// 寄せたときに選んだ日が残るか（3a-4）は画面の動きなので CI と実機で確かめる。
/// </summary>
public class Review3707Test
{
    private static readonly EditHeaderCounts Ready = new(Month: "2026年11月", Staff: 5, Shifts: 4, Issues: 0);

    [Fact]
    public void MonthlyHeaderKeepsOnlyTheInputCheck()
    {
        var p = CellSheetLogic.EditHeaderPlanOf(0, Ready, panelOpen: false, ranBeforeEdit: false, running: false);
        Assert.Equal("月次条件（2026年11月）", p.Title);
        Assert.Equal(new[] { "入力診断 問題なし" }, p.Points);
        Assert.Equal(EditHeaderPrimary.EditNeed, p.Primary);
        Assert.Null(p.Secondary);
        Assert.True(CellSheetLogic.EditBarSecondary(p));
    }

    [Fact]
    public void MonthlyPrimaryTable()
    {
        EditHeaderPrimary? Prim(EditHeaderCounts? c = null, bool panel = false, bool edited = false, bool running = false) =>
            CellSheetLogic.EditHeaderPlanOf(0, c ?? Ready, panel, edited, running).Primary;
        Assert.Equal(EditHeaderPrimary.EditNeed, Prim());
        Assert.Equal(EditHeaderPrimary.Rerun, Prim(edited: true));
        Assert.Equal(EditHeaderPrimary.Panel, Prim(panel: true, edited: true));
        Assert.Null(Prim(panel: true, running: true));
        Assert.Equal(EditHeaderPrimary.OpenMaster, Prim(Ready with { Shifts = 0, Staff = 0 }));
        Assert.Equal(EditHeaderPrimary.AddStaff, Prim(Ready with { Staff = 0 }));
        // 塗りは 1 つ（Q10）: Rerun のときだけ下部バーが塗り。
        Assert.False(CellSheetLogic.EditBarSecondary(CellSheetLogic.EditHeaderPlanOf(0, Ready, false, true, false)));
        Assert.True(CellSheetLogic.EditBarSecondary(CellSheetLogic.EditHeaderPlanOf(0, Ready, true, true, false)));
        Assert.False(CellSheetLogic.EditBarSecondary(CellSheetLogic.EditHeaderPlanOf(0, Ready, false, false, true)));
    }

    [Fact]
    public void MonthlyPointsVariants()
    {
        var p = CellSheetLogic.EditHeaderPlanOf(0, Ready with { Month = "", Issues = 3, WishConflicts = true }, false, false, false);
        Assert.Equal("月次条件", p.Title);
        Assert.Equal(new[] { "入力診断 見直し 3件" }, p.Points);
        Assert.Equal(EditHeaderSecondary.WishConflicts, p.Secondary);
    }

    [Fact]
    public void CondNavLabelsCarryTheCounts()
    {
        Assert.Equal(("希望シフト（3人）", "日別の必要人数（例外2件）"), CellSheetLogic.CondNavLabels(new WishEntryCounts(3, 1, 2), needStdOk: true, needExceptions: 2));
        Assert.Equal(("希望シフト（0人）", "日別の必要人数"), CellSheetLogic.CondNavLabels(new WishEntryCounts(0, 0, 5), needStdOk: true, needExceptions: 0));
        Assert.Equal("日別の必要人数（未設定）", CellSheetLogic.CondNavLabels(new WishEntryCounts(0, 0, 5), needStdOk: false, needExceptions: 2).Need);
    }

    [Fact]
    public void WishEntryTextCountsPeopleInNin()
    {
        Assert.Equal("入力あり 2人・未入力 1人", WishEntryCounts.Of(3, new[] { "0,1", "1,2", "1,3" }, Array.Empty<string>()).Text());
        Assert.DoesNotContain("名", new WishEntryCounts(3, 1, 2).Text());
    }

    /// <summary>［そろえて組み直す］の結果の文。左の数字は押す前の合計で、単位の違う数は足さない。</summary>
    [Fact]
    public void EqualizeResolveTexts()
    {
        static MagiEngine.V6.ViolationReport Rep(int hard, params (string Key, int N)[] by) => new(new Dictionary<string, string>(), new Dictionary<string, string>(), new Dictionary<string, string>(),
            by.ToDictionary(x => x.Key, x => x.N), Total: hard + 1, Hard: hard, Soft: 1, WeightedScore: 0.0);
        var was = Rep(0, ("c1", 3), ("high", 2), ("fair", 12)); var now = Rep(0, ("c1", 2), ("high", 1), ("fair", 9));
        Assert.Equal("回数をそろえて組み直しました: 入れ替え 3件・要調整 3件・2回・12pt→2件・1回・9pt（元に戻せます）", CellSheetLogic.GroupEqualizeResolveText(3, was, now, resolved: true));
        Assert.Equal("回数をそろえて組み直しました: 入れ替え 0件・要調整 3件・2回・12pt→0件（元に戻せます）", CellSheetLogic.GroupEqualizeResolveText(0, was, Rep(0), resolved: true));
        // 必須は前後のどちらかにあるときだけ言う
        Assert.Equal("回数をそろえて組み直しました: 入れ替え 3件・必須 1件・2人→0件・要調整 0件→0件（元に戻せます）", CellSheetLogic.GroupEqualizeResolveText(3, Rep(3, ("c3n", 1), ("covU", 2)), Rep(0), resolved: true));
        Assert.Equal("グループ内の回数をそろえました: 入れ替え 3件（この端末では組み直しを使えません）", CellSheetLogic.GroupEqualizeResolveText(3, was, now, resolved: false, unfixedStaff: 2));
        // 組み直しを走らせなかった（固定する回数が無い）ときは「組み直しました」とも「使えません」とも言わない
        Assert.Equal("グループ内の回数をそろえました: 入れ替え 3件（空きマスのある人がいるため、組み直しはしていません）", CellSheetLogic.GroupEqualizeSkippedResolveText(3));
        // 組み直しは空きマスを必ず埋める＝埋めた数も言う
        Assert.EndsWith("（元に戻せます）。空きマス 5個も埋めました。空きマスのある 2人は回数を固定していません", CellSheetLogic.GroupEqualizeResolveText(3, was, now, resolved: true, unfixedStaff: 2, filled: 5));
        // 勤務表が変わらなかったとき: 組み直しを走らせていなければ「組み直しましたが」と言わない
        Assert.Equal(CellSheetLogic.GroupEqualizeNoTarget, CellSheetLogic.GroupEqualizeUnchangedText(noTarget: true, resolved: true, unfixedStaff: 1));
        Assert.Equal(CellSheetLogic.GroupEqualizeNone, CellSheetLogic.GroupEqualizeUnchangedText(noTarget: false, resolved: false, unfixedStaff: 1));
        Assert.Equal(CellSheetLogic.GroupEqualizeResolveUnchanged, CellSheetLogic.GroupEqualizeUnchangedText(noTarget: false, resolved: true));
        Assert.Equal(CellSheetLogic.GroupEqualizeResolveUnchanged + "。空きマスのある 1人は回数を固定していません", CellSheetLogic.GroupEqualizeUnchangedText(noTarget: false, resolved: true, unfixedStaff: 1));
        Assert.DoesNotContain("組み直し", CellSheetLogic.GroupEqualizeNone);
        Assert.DoesNotContain("組み直し", CellSheetLogic.GroupEqualizeNoTarget);
    }

    [Fact]
    public void WishCardTexts()
    {
        Assert.Equal("佐藤さん：希望 3件・拡張希望 1件", CellSheetLogic.WishStaffSummary("佐藤", 3, 1));
        Assert.Equal("11/24(火)のぶつかる希望を見る", CellSheetLogic.WishConflictLinkText("11/24(火)"));
        Assert.Equal("3日を夜の希望にする", CellSheetLogic.WishApplyButton(3, "夜"));
        Assert.Equal("2日を選んだシフト以外にする", CellSheetLogic.ExtWishApplyButton(2));
        Assert.Equal("グループ内の回数をそろえました: 入れ替え 3件", CellSheetLogic.GroupEqualizeDoneText(3));
        // 対象なしは、そろえられない理由（希望・固定…）を言う文とは別（C# には組み直しの段が無い＝どの文も「組み直し」と言わない）
        Assert.NotEqual(CellSheetLogic.GroupEqualizeNone, CellSheetLogic.GroupEqualizeNoTarget);
        Assert.All(new[] { CellSheetLogic.GroupEqualizeNone, CellSheetLogic.GroupEqualizeNoTarget, CellSheetLogic.GroupEqualizeComputing, CellSheetLogic.GroupEqualizeBusy },
            t => Assert.DoesNotContain("組み直し", t));
        Assert.Equal("すべてのシフトをそろえる", CellSheetLogic.GroupEqualizeConfirmText(10, 10));
        Assert.Equal("選んだ 2種類をそろえる", CellSheetLogic.GroupEqualizeConfirmText(2, 10));
        Assert.Null(CellSheetLogic.ExtWishRemainText(new[] { "休", "日", "夜" }, new HashSet<int>()));
        Assert.Equal("この日に入れるのは 日 だけ（×のシフトは入りません）", CellSheetLogic.ExtWishRemainText(new[] { "休", "日", "夜" }, new HashSet<int> { 0, 2 }));
        Assert.Equal("すべて選ぶと、この日に入れるシフトがなくなります", CellSheetLogic.ExtWishRemainText(new[] { "休", "日" }, new HashSet<int> { 0, 1 }));
        Assert.Equal("4日に適用する", CellSheetLogic.NeedApplyButton(4));
        Assert.Equal("⚠「夜」は佐藤さんの担当外です。希望は登録できますが、配置すると必須違反になります。", CellSheetLogic.WishOutOfScopeNote("夜", "佐藤"));
        Assert.Equal("拡張希望を登録できませんでした。希望のある日だけです。日かシフトを選び直して、もう一度登録してください。", CellSheetLogic.ExtWishFailedText("希望のある日だけです。"));
    }

    [Fact]
    public void EditReturnBandPutsProblemFirstInTwoLines()
    {
        var r = new EditReturn("なおし方", EditReturn.Guided, Problem: "11/24(火) の A4 が 1人 足りません");
        Assert.Equal(new[] { "11/24(火) の A4 が 1人 足りません", "直したら「なおし方」へ戻れます。" }, CellSheetLogic.EditReturnLines(r));
        Assert.Equal(new[] { EditReturn.Line(r with { Problem = null }) }, CellSheetLogic.EditReturnLines(r with { Problem = null }));
        Assert.Null(CellSheetLogic.EditReturnProblem(Array.Empty<MagiEngine.V6.CoverageShortfall>(), 0, 3));
        Assert.Null(CellSheetLogic.EditReturnProblem(Array.Empty<MagiEngine.V6.CoverageShortfall>(), null, null));
    }
}
