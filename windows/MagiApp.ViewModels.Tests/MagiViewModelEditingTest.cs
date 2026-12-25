using MagiApp.ViewModels.Tests.TestSupport;
using MagiApp.ViewModels.Work;
using MagiEngine.Model;
using MagiEngine.V6;
// MagiEngine.Model.Range vs System.Range — same alias as MinimalState.cs, for the same reason.
using Range = MagiEngine.Model.Range;

namespace MagiApp.ViewModels.Tests;

/// <summary>
/// [フェーズ9 ピース8] <c>MagiViewModel.kt</c> のうち「盤面を直接編集する」「構造を直接編集する」系の
/// 全エディタ・クエリ（<c>MagiViewModel.Editing.cs</c> のクラスKDoc参照）の検証。Kotlin原本には
/// 専用テストが無い（<c>UiStateTest</c>/<c>MagiViewModelTest</c>/<c>MagiViewModelDiagnosticsTest</c>/
/// <c>MagiViewModelPersistenceTest</c> と同じ経緯、各クラスKDoc参照）。
///
/// このピースの全編集ガード（<c>OptimizeInFlight</c>）は <see cref="MagiViewModel.OptimizeInFlight"/>
/// 経由で <see cref="OptimizationRepository.Running"/> も読むため、<see cref="MagiViewModelTest"/>/
/// <see cref="MagiViewModelPersistenceTest"/> と同じ直列コレクションに属する。ファイルI/Oを伴わない
/// （<c>AutoSave</c> は <c>_hydrated==false</c> の既定状態では no-op）ため、<c>DataDir</c> の一時
/// ディレクトリ注入は不要——プレーンな <c>new MagiViewModel()</c> で構わない。
/// </summary>
[Collection("OptimizationRepositoryState")]
public class MagiViewModelEditingTest
{
    public MagiViewModelEditingTest()
    {
        OptimizationRepository.SetRunning(false);
        OptimizationRepository.Clear();
    }

    // ===================================================================
    // AllowedShiftsFor / GetSetupCounts / WishOutOfScopeCount
    // ===================================================================

    /// <summary>Kotlin <c>setObjectiveMethod</c> の実行中ガード: 背景の最適化が走っている間は方式を変えない（採否が 2 つの重みで混ざる）。</summary>
    [Fact]
    public void SetObjectiveMethodIsRejectedWhileOptimizing()
    {
        var vm = new MagiViewModel();
        OptimizationRepository.SetRunning(true);
        try
        {
            vm.SetObjectiveMethod(ObjectiveMethod.Priority);
            Assert.Equal(ObjectiveMethod.Weights, ObjectiveWeights.Method);
            Assert.True(vm.Ui.MessageIsError);
        }
        finally
        {
            OptimizationRepository.SetRunning(false);
            ObjectiveWeights.Method = ObjectiveMethod.Weights;
        }
    }

    [Fact]
    public void RestShiftIndexResolvesTheRestShiftAndDefaultsToSentinelWhenUnloaded()
    {
        // [backlog#24] 未読み込み/休が無い設定はどのシフトにも一致しない番兵 -1（旧: 0固定）。
        Assert.Equal(-1, new MagiViewModel().RestShiftIndex());
        var vm = new MagiViewModel { _state = ThreeShiftTwoGroupState() };
        Assert.Equal(ScheduleUtil.RestShiftIndex(ThreeShiftTwoGroupState()), vm.RestShiftIndex());
    }

    [Fact]
    public void AllowedShiftsForReturnsTheGroupsBucket()
    {
        var st = ThreeShiftTwoGroupState();
        var vm = new MagiViewModel { _state = st };

        Assert.Equal(new[] { 0, 1 }, vm.AllowedShiftsFor(0)); // 職員A: G0 canDo 休,A only
        Assert.Equal(new[] { 0, 1, 2 }, vm.AllowedShiftsFor(1)); // 職員B: G1 canDo all
    }

    [Fact]
    public void AllowedShiftsForReturnsEmptyWithoutLoadedState()
    {
        var vm = new MagiViewModel();
        Assert.Empty(vm.AllowedShiftsFor(0));
    }

    [Fact]
    public void MonthlyChecklistIsAllEmptyWithoutLoadedState()
    {
        var view = new MagiViewModel().MonthlyChecklist();
        Assert.Equal(new MagiViewModel.MonthlyChecklistView(0, 0, false, 0, 0, new WishEntryCounts(0, 0, 0)), view);
    }

    [Fact]
    public void MonthlyChecklistCountsWishStaffDistinctlyAndNeedStdFromAnyNonBlankNeed1()
    {
        // 職員0 に希望 2 件・職員1 に 1 件 → 希望あり職員は 2 名（件数 3 ではない）。例外は needDay1/needDay2 の和集合キー数。
        var st = MinimalState.Build(
            shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("A", "A", "1", "") },
            wishes: new Dictionary<string, int> { ["0,0"] = 1, ["0,3"] = 1, ["1,2"] = 0 },
            needDay1: new Dictionary<string, string> { ["1,0"] = "2" },
            needDay2: new Dictionary<string, string> { ["1,0"] = "3", ["1,4"] = "1" });
        var vm = new MagiViewModel { _state = st };
        Assert.Equal(new MagiViewModel.MonthlyChecklistView(2, 2, true, 2, 0, new WishEntryCounts(Entered: 2, ExtOnly: 0, NoInput: 0)), vm.MonthlyChecklist());

        var noStd = new MagiViewModel { _state = MinimalState.Build() };
        Assert.False(noStd.MonthlyChecklist().NeedStdOk);
        Assert.Equal(0, noStd.MonthlyChecklist().WishStaff);
    }

    [Fact]
    public void StaffingRealityIsEmptyWithoutLoadedStateOrWithoutAnyDemand()
    {
        Assert.Empty(new MagiViewModel().StaffingReality());
        Assert.Empty(new MagiViewModel { _state = MinimalState.Build() }.StaffingReality());
    }

    [Fact]
    public void StaffingRealityCountsCanDoStaffAndSumsDailyDemandIncludingDayOverrides()
    {
        // G0 は 休/A のみ担当可（B は担当不可）。A: need1=1 ×7日、B: need1=2 ×7日 ＋ 3日目だけ例外で 3。
        var st = MinimalState.Build(
            shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("A", "A", "1", ""), new("B", "B", "2", "") },
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 0 } },
            needDay1: new Dictionary<string, string> { ["2,2"] = "3" });
        var rows = new MagiViewModel { _state = st }.StaffingReality();

        Assert.Equal(2, rows.Count);
        Assert.Equal(new MagiViewModel.StaffingRealityRow("A", 2, 7, 1), rows[0]);
        Assert.Equal(new MagiViewModel.StaffingRealityRow("B", 0, 15, 3), rows[1]);
    }

    [Fact]
    public void GetSetupCountsReturnsZeroesWithoutLoadedState()
    {
        var vm = new MagiViewModel();
        var counts = vm.GetSetupCounts();
        Assert.Equal(new MagiViewModel.SetupCounts(0, 0, 0, 0, 0, 0, 0, 0, false), counts);
    }

    [Fact]
    public void GetSetupCountsTalliesAllFieldsForTheDefaultFixture()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        var counts = vm.GetSetupCounts();
        Assert.Equal(new MagiViewModel.SetupCounts(7, 2, 2, 1, 0, 0, 0, 0, false), counts);
    }

    [Fact]
    public void GetSetupCountsSumsConstraintFamiliesAndRangesAndWishes()
    {
        var st = MinimalState.Build(
            wishes: new Dictionary<string, int> { ["0,0"] = 1 },
            needDay1: new Dictionary<string, string> { ["1,0"] = "2" },
            needDay2: new Dictionary<string, string> { ["1,0"] = "3" },
            staffRange: new Dictionary<string, Range> { ["0,1"] = new("1", "2") },
            cons1: new List<C1Row> { new("5", "休", "2") },
            cons2: new List<C2Row> { new("A", "3") },
            cons41: new List<C41Row> { new("G0", "A", "1", "2") },
            cons42: new List<C42Row> { new("G0", "G0", "休", "A") },
            use2Patterns: true) with { ExtWishes = new List<ExtWish> { new(1, new[] { "2025-12-03" }, new[] { "A" }) } };
        var vm = new MagiViewModel { _state = st };

        var counts = vm.GetSetupCounts();

        Assert.Equal(2, counts.Wishes);   // [3.646.0] 希望 1 件＋拡張希望 1 件（登録の有無に数える）
        Assert.Equal(2, counts.NeedDay); // needDay1 + needDay2, each keyed separately
        Assert.Equal(4, counts.Constraints); // cons1+cons2+cons41+cons42 (cons3 family all empty here)
        Assert.Equal(1, counts.Ranges);
        Assert.True(counts.Use2);
    }

    [Fact]
    public void ClearOutOfScopeWishesRemovesEveryWishTheStaffCannotDoInOneUndoStep()
    {
        // 職員A(G0: 休,A のみ) の B 希望 2 件が担当外。診断(SettingIssues)が空でも現在の state から判定する。
        var st = ThreeShiftTwoGroupState(wishes: new Dictionary<string, int> { ["0,0"] = 1, ["1,0"] = 2, ["0,1"] = 2, ["0,2"] = 2 });
        // Undo のスナップショットは盤面込み（SnapNow）なので _currentSchedule が要る。
        var vm = new MagiViewModel { _state = st, _currentSchedule = MinimalState.BuildSchedule() };

        vm.ClearOutOfScopeWishes();

        Assert.Equal(new[] { "0,0", "1,0" }, vm._state!.Wishes.Keys.OrderBy(k => k));
        Assert.Equal("担当外の希望を2件クリアしました", vm.Ui.OpNotice!.Text);
        Assert.True(vm.Ui.OpNotice.Undoable);
        vm.Undo(); // 1回の Undo で 4 件へ戻る（件数ぶん積んでいない）
        Assert.Equal(4, vm._state!.Wishes.Count);
    }

    [Fact]
    public void ClearOutOfScopeWishesIgnoresStaleIssuesAndIsANoOpWhenEveryWishIsInScope()
    {
        // 古い診断が「0,0 を削除」と言っていても、いまの設定で担当可能なら消さない。
        var vm = new MagiViewModel { _state = ThreeShiftTwoGroupState(wishes: new Dictionary<string, int> { ["0,0"] = 1 }), _currentSchedule = MinimalState.BuildSchedule() };
        vm.Ui.SettingIssues = new[] { new SettingIssue(IssueKind.Wish, "職員A 1日", "…", "…", SettingFixAction.RemoveWish, "削除", WishKey: "0,0") };
        vm.ClearOutOfScopeWishes();
        Assert.Single(vm._state!.Wishes);
        vm.Undo(); // 何も積んでいないので状態は変わらない
        Assert.Single(vm._state!.Wishes);
    }

    [Fact]
    public void WishOutOfScopeCountCountsOnlyWishesForShiftsTheStaffCannotDo()
    {
        var st = ThreeShiftTwoGroupState(wishes: new Dictionary<string, int>
        {
            ["0,0"] = 1, // 職員A(G0, canDo 休,A) wishes A — in scope
            ["1,0"] = 2, // 職員B(G1, canDo all) wishes B — in scope
            ["0,1"] = 2, // 職員A wishes B — OUT of scope (G0 cannot do B)
        });
        var vm = new MagiViewModel { _state = st };

        Assert.Equal(1, vm.WishOutOfScopeCount());
    }

    [Fact]
    public void WishOutOfScopeCountReturnsZeroWithoutLoadedState()
    {
        var vm = new MagiViewModel();
        Assert.Equal(0, vm.WishOutOfScopeCount());
    }

    // ===================================================================
    // ApplyWishes
    // ===================================================================

    [Fact]
    public void ApplyWishesAppliesInScopeWishesOnlyByDefault()
    {
        var st = ThreeShiftTwoGroupState(wishes: new Dictionary<string, int>
        {
            ["0,0"] = 1, // 職員A: 休->A, in scope
            ["1,0"] = 2, // 職員B: 休->B, in scope
            ["0,1"] = 2, // 職員A day1: out of scope (skipped entirely, not even counted as oos)
        });
        var vm = new MagiViewModel { _state = st, _currentSchedule = ThreeShiftSchedule() };

        vm.ApplyWishes(includeOutOfScope: false);

        Assert.Equal(1, vm._currentSchedule![0][0]);
        Assert.Equal(2, vm._currentSchedule![1][0]);
        Assert.Equal(0, vm._currentSchedule![0][1]); // untouched — out-of-scope wish was skipped
        Assert.False(vm.Ui.MessageIsError);
        Assert.True(vm.Ui.HasResult);
        // 結果は「元に戻す」付きの通知（再検査の文言では上書きされない）。
        Assert.Equal("希望を反映: 2件", vm.Ui.OpNotice!.Text);
        Assert.True(vm.Ui.OpNotice.Undoable);
        // 背景チェックの完了ログが先に先頭へ積まれることがあるので、位置でなく中身で探す。
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("[I]") && l.Contains("希望を勤務表へ反映 2件"));
        vm.UndoNotice(vm.Ui.OpNotice);   // 通知は反映で積んだ段に結ぶ
        Assert.Equal(0, vm._currentSchedule![0][0]);
        Assert.Equal(0, vm._currentSchedule![1][0]);
    }

    [Fact]
    public void ApplyWishesIncludesOutOfScopeWishesWhenRequested()
    {
        var st = ThreeShiftTwoGroupState(wishes: new Dictionary<string, int>
        {
            ["0,0"] = 1,
            ["1,0"] = 2,
            ["0,1"] = 2, // out of scope, now included
        });
        var vm = new MagiViewModel { _state = st, _currentSchedule = ThreeShiftSchedule() };

        vm.ApplyWishes(includeOutOfScope: true);

        Assert.Equal(2, vm._currentSchedule![0][1]);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("[W]") && l.Contains("希望を勤務表へ反映 3件（担当外 1件含む）")); // oos>0 → warn level
    }

    [Fact]
    public void ApplyWishesIsBlockedWhileAJobIsInFlight()
    {
        var st = ThreeShiftTwoGroupState(wishes: new Dictionary<string, int> { ["0,0"] = 1 });
        var vm = new MagiViewModel { _state = st, _currentSchedule = ThreeShiftSchedule() };
        vm.BeginBoardJob("勤務表をつくる");

        vm.ApplyWishes(false);

        Assert.Equal(0, vm._currentSchedule![0][0]); // unchanged
        Assert.True(vm.Ui.MessageIsError);
    }

    [Fact]
    public void ApplyWishesIsANoOpWithoutLoadedState()
    {
        var vm = new MagiViewModel();
        vm.ApplyWishes(false); // must not throw
        Assert.Null(vm.Ui.Message);
    }

    // ===================================================================
    // CaptureAlternatives / ApplyAlternative
    // ===================================================================

    [Fact]
    public async Task CaptureAlternativesBuildsPerAltSummaries()
    {
        var st = MinimalState.Build();
        var vm = new MagiViewModel { _state = st };
        var altA = MinimalState.BuildSchedule();
        var altB = MinimalState.BuildSchedule();
        altB[0][0] = 1;

        await vm.CaptureAlternatives(new[] { altA, altB });

        // 今の盤面が無いときは比べない（今より多い／少ないを添えない）。
        Assert.Equal(new[] { "案1：必須違反 0件", "案2：必須違反 0件" }, vm.Ui.Alternatives);
        Assert.Equal(new[] { false, false }, vm.Ui.AlternativesWorse);
    }

    [Fact]
    public async Task CaptureAlternativesIsANoOpWithoutLoadedState()
    {
        var vm = new MagiViewModel();
        await vm.CaptureAlternatives(new[] { MinimalState.BuildSchedule() });
        Assert.Empty(vm.Ui.Alternatives);
    }

    [Fact]
    public async Task ApplyAlternativeAppliesTheChosenScheduleAndRefreshesReport()
    {
        var st = MinimalState.Build();
        var vm = new MagiViewModel { _state = st, _currentSchedule = MinimalState.BuildSchedule() };
        var alt = MinimalState.BuildSchedule();
        alt[0][0] = 1;
        await vm.CaptureAlternatives(new[] { alt });

        vm.ApplyAlternative(0);
        Assert.NotNull(vm.LastApplyAlternativeTask);
        await vm.LastApplyAlternativeTask!;

        Assert.Equal(1, vm._currentSchedule![0][0]);
        Assert.Equal("他の案 1 を適用しました: 必須違反 なし・要調整 6pt", vm.Ui.Message);
        Assert.False(vm.Ui.MessageIsError);
        Assert.True(vm.Ui.HasResult);
        Assert.True(vm.Ui.EngineRan);   // 案も自動作成の結果＝「手で編集」にしない
    }

    /// <summary>[Android 3.727.34] 案の行（札・減る・増える）は反映しても残り、元に戻すで印と一緒に戻る。</summary>
    [Fact]
    public async Task AlternativeLinesSurviveApplyAndUndo()
    {
        var st = MinimalState.Build();
        var vm = new MagiViewModel { _state = st, _currentSchedule = MinimalState.BuildSchedule() };
        var alt = MinimalState.BuildSchedule();
        alt[0][0] = 1;
        await vm.CaptureAlternatives(new[] { alt });
        Assert.Single(vm.Ui.AlternativeLines);
        var lines = vm.Ui.AlternativeLines;
        var worse = vm.Ui.AlternativesWorse;

        vm.ApplyAlternative(0);
        await vm.LastApplyAlternativeTask!;
        Assert.Equal(lines, vm.Ui.AlternativeLines);
        Assert.Equal(0, vm.Ui.AlternativeApplied);

        vm.Undo();
        Assert.Equal(lines, vm.Ui.AlternativeLines);
        Assert.Equal(worse, vm.Ui.AlternativesWorse);
        Assert.Equal(-1, vm.Ui.AlternativeApplied);
    }

    [Fact]
    public void ApplyAlternativeIgnoresOutOfRangeIndex()
    {
        var st = MinimalState.Build();
        var sched = MinimalState.BuildSchedule();
        var vm = new MagiViewModel { _state = st, _currentSchedule = sched };

        vm.ApplyAlternative(0); // no CaptureAlternatives call — index 0 is out of range for an empty list

        Assert.Same(sched, vm._currentSchedule);
        Assert.Null(vm.LastApplyAlternativeTask);
    }

    [Fact]
    public async Task ApplyAlternativeIsBlockedWhileAJobIsInFlight()
    {
        var st = MinimalState.Build();
        var vm = new MagiViewModel { _state = st, _currentSchedule = MinimalState.BuildSchedule() };
        var alt = MinimalState.BuildSchedule();
        alt[0][0] = 1;
        await vm.CaptureAlternatives(new[] { alt });
        vm.BeginBoardJob("勤務表をつくる");

        vm.ApplyAlternative(0);

        Assert.Equal(0, vm._currentSchedule![0][0]); // unchanged
        Assert.True(vm.Ui.MessageIsError);
        Assert.Null(vm.LastApplyAlternativeTask);
    }

    // ===================================================================
    // SetCell / SetCells
    // ===================================================================

    [Fact]
    public async Task SetCellChangesTheCellAndTriggersARecheck()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.SetCell(0, 0, 1);
        Assert.NotNull(vm.LastRefreshCheckTask);
        await vm.LastRefreshCheckTask!;

        Assert.Equal(1, vm._currentSchedule![0][0]);
        Assert.Equal(1, vm.Ui.Schedule[0][0]);
        // hard=0 だが、7日全休の均一盤面から1セルだけ動かすと fair/weekly のソフト偏差が実際に発火する
        // （エンジンの正しい挙動——0を仮定しない、ScratchDebugBreakdown で実測済み: fair=2 weekly=2）。
        Assert.Equal("調べました: 必須違反 なし・要調整 6pt", vm.Ui.Message);
        Assert.Equal(1, vm.UndoStackCount);
    }

    [Fact]
    public void SetCellIsANoOpWhenTheValueIsUnchanged()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.SetCell(0, 0, 0); // already rest

        Assert.Equal(0, vm.UndoStackCount);
        Assert.Null(vm.LastRefreshCheckTask);
        Assert.Null(vm.Ui.Message);
    }

    [Fact]
    public void SetCellIsBlockedWhileAJobIsInFlight()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.BeginBoardJob("勤務表をつくる");

        vm.SetCell(0, 0, 1);

        Assert.Equal(0, vm._currentSchedule![0][0]);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Null(vm.LastRefreshCheckTask);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 100)]
    public void SetCellIgnoresOutOfRangeIndices(int i, int j)
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.SetCell(i, j, 1);

        Assert.Equal(0, vm.UndoStackCount);
        Assert.Null(vm.LastRefreshCheckTask);
    }

    [Theory]
    [InlineData(2)]   // == Shifts.Count（既定フィクスチャはシフト 2 種）
    [InlineData(99)]
    [InlineData(-2)]
    public void SetCellRejectsUnknownShiftWithoutUndoAutoSaveOrRecheck(int shift)
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.SetCell(0, 0, shift);

        Assert.Equal(0, vm._currentSchedule![0][0]);
        Assert.Equal(0, vm.UndoStackCount);
        Assert.Null(vm.LastRefreshCheckTask);
        Assert.Null(vm.LastAutoSaveTask);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("今の設定にないため、勤務表は変えていません", vm.Ui.Message);
    }

    [Fact]
    public void SetCellAcceptsMinusOneAsUnassigned()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.SetCell(0, 0, -1);
        Assert.Equal(-1, vm._currentSchedule![0][0]);
        Assert.Equal(1, vm.UndoStackCount);
    }

    [Fact]
    public void SetCellsRejectsUnknownShiftForTheWholeBatch()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.SetCells(new[] { (0, 0), (0, 1), (1, 0) }, 2);

        Assert.All(new[] { vm._currentSchedule![0][0], vm._currentSchedule![0][1], vm._currentSchedule![1][0] }, x => Assert.Equal(0, x));
        Assert.Equal(0, vm.UndoStackCount);
        Assert.Null(vm.LastRefreshCheckTask);
        Assert.True(vm.Ui.MessageIsError);
    }

    [Fact]
    public async Task SetCellsChangesMultipleCellsInASingleUndoStep()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.SetCells(new[] { (0, 0), (0, 1), (1, 0) }, 1);
        await vm.LastRefreshCheckTask!;

        Assert.Equal(1, vm._currentSchedule![0][0]);
        Assert.Equal(1, vm._currentSchedule![0][1]);
        Assert.Equal(1, vm._currentSchedule![1][0]);
        Assert.Equal(1, vm.UndoStackCount); // single PushUndo for the whole batch
    }

    [Fact]
    public void SetCellsSkipsCellsAlreadyAtTheTargetValue()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm._currentSchedule![0][0] = 1; // pre-set directly, bypassing SetCell

        vm.SetCells(new[] { (0, 0), (0, 1) }, 1);

        Assert.Equal("職員Aさん 12/2(火) の 1マスを A に一括変更しました", vm.Ui.OpNotice!.Text);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("手で変更: 1セル → A（一括）"));
    }

    [Fact]
    public void SetCellsIsANoOpWhenNoCellsChange()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.SetCells(new[] { (0, 0) }, 0); // already rest

        Assert.Equal(0, vm.UndoStackCount);
        Assert.Null(vm.Ui.Message);
    }

    [Fact]
    public void SetCellsIgnoresOutOfRangeCellsWithinTheBatch()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.SetCells(new[] { (0, 0), (-1, 0), (0, 999) }, 1);

        // 範囲外の2マスは無視され、有効な1マスだけが変更される。
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("手で変更: 1セル → A（一括）"));
    }

    [Fact]
    public void SetCellsIsBlockedWhileAJobIsInFlight()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.BeginBoardJob("勤務表をつくる");

        vm.SetCells(new[] { (0, 0) }, 1);

        Assert.Equal(0, vm._currentSchedule![0][0]);
        Assert.True(vm.Ui.MessageIsError);
    }

    // ===================================================================
    // ShortageFixCandidates
    // ===================================================================

    [Fact]
    public void ShortageFixCandidatesExcludesStaffWhoCannotDoTheShift()
    {
        // 職員A(G0, canDo 休,A only) is excluded from shift B; 職員B(G1, canDo all) is not.
        var st = ThreeShiftTwoGroupState();
        var vm = new MagiViewModel { _state = st, _currentSchedule = ThreeShiftSchedule() };

        var candidates = vm.ShortageFixCandidates(dayIndex: 0, shiftIndex: 2 /* B */);

        Assert.Single(candidates);
        Assert.Equal(1, candidates[0].StaffIndex);
        Assert.True(candidates[0].FromRest);
    }

    /// <summary>[Android 3.508.2] 上限 0〜0 のシフトは候補に出さない（最適化器・FixSuggester・Sanity 代用要員と同じ mayPlace 基準）。</summary>
    [Fact]
    public void ShortageFixCandidatesExcludesStaffWithZeroCapOnTheShift()
    {
        var st = ThreeShiftTwoGroupState() with { StaffRange = new Dictionary<string, Range> { ["1,2"] = new("0", "0") } };
        var vm = new MagiViewModel { _state = st, _currentSchedule = ThreeShiftSchedule() };
        Assert.Empty(vm.ShortageFixCandidates(dayIndex: 0, shiftIndex: 2 /* B */));   // 職員B は B の上限 0、職員A は担当不可
    }

    [Fact]
    public void ShortageFixCandidatesExcludesOnlyWishLockForADifferentShiftNotAMatchingOne()
    {
        var shifts = new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("A", "A", "", ""), new("B", "B", "", "") };
        var staff = new List<Staff> { new("職員1", 0), new("職員2", 0), new("職員3", 0) };
        var schedule = new List<IReadOnlyList<int>> { new[] { 0 }, new[] { 0 }, new[] { 0 } };
        var st = MinimalState.Build(
            startDate: "2025-12-01", endDate: "2025-12-01",
            shifts: shifts, staffList: staff, schedule: schedule,
            wishes: new Dictionary<string, int>
            {
                ["0,0"] = 1, // 職員1 wishes A — locked to a DIFFERENT shift than the target (B) -> excluded
                ["1,0"] = 2, // 職員2 wishes B — locked to the SAME shift as the target -> not excluded
            });
        var vm = new MagiViewModel { _state = st, _currentSchedule = st.Schedule.ToIntArray2D() };

        var candidates = vm.ShortageFixCandidates(dayIndex: 0, shiftIndex: 2 /* B */);

        Assert.Equal(new[] { 1, 2 }, candidates.Select(c => c.StaffIndex).OrderBy(x => x));
        Assert.DoesNotContain(candidates, c => c.StaffIndex == 0);
    }

    [Fact]
    public void ShortageFixCandidatesExcludesStaffWhoWouldCreateAForbiddenRun()
    {
        var shifts = new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("A", "A", "", "") };
        var staff = new List<Staff> { new("職員1", 0), new("職員2", 0) };
        // day0/day1: staff0 stays 休/休 (assigning A on day1 completes the forbidden run 休->A);
        // staff1 is A/休 (assigning A on day1 does NOT match the forbidden run's first element).
        var schedule = new List<IReadOnlyList<int>> { new[] { 0, 0 }, new[] { 1, 0 } };
        var st = MinimalState.Build(
            startDate: "2025-12-01", endDate: "2025-12-02",
            shifts: shifts, staffList: staff, schedule: schedule,
            cons3n: new List<C3Row> { new(new List<string> { "休", "A" }) });
        var vm = new MagiViewModel { _state = st, _currentSchedule = st.Schedule.ToIntArray2D() };

        var candidates = vm.ShortageFixCandidates(dayIndex: 1, shiftIndex: 1 /* A */);

        Assert.Single(candidates);
        Assert.Equal(1, candidates[0].StaffIndex);
    }

    [Fact]
    public void ShortageFixCandidatesOrdersRestFirstAndExcludesCoverageHoleCreators()
    {
        var shifts = new List<Shift>
        {
            new("休", "休", "", "", ShiftRole.Rest),
            new("A", "A", "2", ""), // need1=2 -> moving someone off A when exactly 2 are on it opens a hole
            new("B", "B", "", ""),
            new("C", "C", "", ""),
        };
        var staff = new List<Staff> { new("職員1", 0), new("職員2", 0), new("職員3", 0), new("職員4", 0) };
        var schedule = new List<IReadOnlyList<int>> { new[] { 1 }, new[] { 1 }, new[] { 0 }, new[] { 3 } };
        var st = MinimalState.Build(startDate: "2025-12-01", endDate: "2025-12-01", shifts: shifts, staffList: staff, schedule: schedule);
        var vm = new MagiViewModel { _state = st, _currentSchedule = st.Schedule.ToIntArray2D() };

        var candidates = vm.ShortageFixCandidates(dayIndex: 0, shiftIndex: 2 /* B */);

        // 職員1/職員2 (on A, need1=2) would open a coverage hole -> excluded.
        // 職員3 (on rest) is included and sorted first; 職員4 (on C, no demand) is included after.
        Assert.Equal(2, candidates.Count);
        Assert.Equal(2, candidates[0].StaffIndex);
        Assert.True(candidates[0].FromRest);
        Assert.Equal(3, candidates[1].StaffIndex);
        Assert.False(candidates[1].FromRest);
    }

    [Fact]
    public void ShortageFixCandidatesReturnsEmptyWithoutLoadedState()
    {
        var vm = new MagiViewModel();
        Assert.Empty(vm.ShortageFixCandidates(0, 0));
    }

    [Fact]
    public void ShortageFixCandidatesReturnsEmptyForOutOfRangeShiftOrDay()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        Assert.Empty(vm.ShortageFixCandidates(0, 99));
        Assert.Empty(vm.ShortageFixCandidates(99, 0));
    }

    // ===================================================================
    // 日別必要人数 (needDay)
    // ===================================================================

    [Fact]
    public void NeedDayOverridesListsAndOrdersEntriesByDayThenShift()
    {
        var st = MinimalState.Build(needDay1: new Dictionary<string, string>
        {
            ["1,2"] = "3",
            ["0,1"] = "2",
            ["1,1"] = "4",
        });
        var vm = new MagiViewModel { _state = st };

        var rows = vm.NeedDayOverrides();

        // key は "{k},{j}"（シフト先・日後）で、ソートは J 昇順→K 昇順。
        // "0,1"→(J=1,K=0)・"1,1"→(J=1,K=1)・"1,2"→(J=2,K=1)。
        Assert.Equal(new[] { (1, 0), (1, 1), (2, 1) }, rows.Select(r => (r.J, r.K)));
    }

    [Fact]
    public void SetNeedDayWritesBothPatternsAndTrimsInput()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };

        vm.SetNeedDay(1, 2, "  3  ", " 5 ");

        Assert.Equal("3", vm._state!.NeedDay1["1,2"]);
        Assert.Equal("5", vm._state!.NeedDay2["1,2"]);
    }

    [Fact]
    public void SetNeedDayRemovesEntryWhenBothBlank()
    {
        var st = MinimalState.Build(
            needDay1: new Dictionary<string, string> { ["1,2"] = "3" },
            needDay2: new Dictionary<string, string> { ["1,2"] = "5" });
        var vm = new MagiViewModel { _state = st };

        vm.SetNeedDay(1, 2, "  ", "");

        Assert.False(vm._state!.NeedDay1.ContainsKey("1,2"));
        Assert.False(vm._state!.NeedDay2.ContainsKey("1,2"));
    }

    [Fact]
    public void RemoveNeedDayDeletesTheKeyFromBothPatterns()
    {
        var st = MinimalState.Build(
            needDay1: new Dictionary<string, string> { ["1,2"] = "3" },
            needDay2: new Dictionary<string, string> { ["1,2"] = "5" });
        var vm = new MagiViewModel { _state = st };

        vm.RemoveNeedDay(1, 2);

        Assert.False(vm._state!.NeedDay1.ContainsKey("1,2"));
        Assert.False(vm._state!.NeedDay2.ContainsKey("1,2"));
    }

    // ===================================================================
    // 個人別の回数 (staffRange)
    // ===================================================================

    [Fact]
    public void SetStaffRangeWritesTrimmedRange()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };

        vm.SetStaffRange(0, 1, " 2 ", " 5 ");

        Assert.Equal(new Range("2", "5"), vm._state!.StaffRange["0,1"]);
    }

    [Fact]
    public void SetStaffRangeRemovesEntryWhenBothBlank()
    {
        var st = MinimalState.Build(staffRange: new Dictionary<string, Range> { ["0,1"] = new("2", "5") });
        var vm = new MagiViewModel { _state = st };

        vm.SetStaffRange(0, 1, "", "  ");

        Assert.False(vm._state!.StaffRange.ContainsKey("0,1"));
    }

    [Fact]
    public void RemoveStaffRangeDeletesTheKey()
    {
        var st = MinimalState.Build(staffRange: new Dictionary<string, Range> { ["0,1"] = new("2", "5") });
        var vm = new MagiViewModel { _state = st };

        vm.RemoveStaffRange(0, 1);

        Assert.False(vm._state!.StaffRange.ContainsKey("0,1"));
    }

    [Fact]
    public void RelaxStaffRangePinWidensByTheGivenDeltasAndClampsAtZero()
    {
        var st = MinimalState.Build(staffRange: new Dictionary<string, Range> { ["0,1"] = new("2", "2") });
        var vm = new MagiViewModel { _state = st };

        vm.RelaxStaffRangePin(0, 1, loDelta: -5, hiDelta: 3);

        // lo: max(2-5, 0) = 0 ; hi: max(2+3, 0) = 5
        Assert.Equal(new Range("0", "5"), vm._state!.StaffRange["0,1"]);
    }

    [Fact]
    public void RelaxStaffRangePinKeepsHiAtLeastLoWhenOnlyLoWidens()
    {
        var st = MinimalState.Build(staffRange: new Dictionary<string, Range> { ["0,1"] = new("2", "2") });
        var vm = new MagiViewModel { _state = st };

        vm.RelaxStaffRangePin(0, 1, loDelta: -1, hiDelta: 0);

        // lo: max(2-1,0)=1 ; hi: max(2+0, newLo=1) = 2 (unchanged, since 2>=1)
        Assert.Equal(new Range("1", "2"), vm._state!.StaffRange["0,1"]);
    }

    [Fact]
    public void RelaxStaffRangePinIsANoOpWhenTheKeyIsMissing()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        vm.RelaxStaffRangePin(0, 1, -1, 1); // no "0,1" entry — must not throw or create one
        Assert.False(vm._state!.StaffRange.ContainsKey("0,1"));
    }

    [Fact]
    public void RelaxStaffRangePinIsANoOpWhenDeltasProduceNoChange()
    {
        var st = MinimalState.Build(staffRange: new Dictionary<string, Range> { ["0,1"] = new("2", "2") });
        var vm = new MagiViewModel { _state = st };

        vm.RelaxStaffRangePin(0, 1, 0, 0);

        Assert.Equal(0, vm.UndoStackCount); // SetStaffRange (which pushes undo via ApplyStructure) was never reached
    }

    [Fact]
    public void RelaxStaffRangePinIsBlockedWhileAJobIsInFlightWithItsOwnMessage()
    {
        var st = MinimalState.Build(staffRange: new Dictionary<string, Range> { ["0,1"] = new("2", "2") });
        var vm = new MagiViewModel { _state = st };
        vm.BeginBoardJob("仕上げ最適化");

        vm.RelaxStaffRangePin(0, 1, -1, 1);

        Assert.Equal(new Range("2", "2"), vm._state!.StaffRange["0,1"]); // unchanged
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("仕上げ最適化", vm.Ui.Message);
    }

    // ===================================================================
    // グループ単位の回数
    // ===================================================================

    [Fact]
    public void GroupLabelsFormatsNameAndKigouWhenTheyDiffer()
    {
        var st = MinimalState.Build(groups: new List<Group> { new("病棟A", "A班"), new("G1", "G1") });
        var vm = new MagiViewModel { _state = st };

        Assert.Equal(new[] { "病棟A·A班", "G1" }, vm.GroupLabels());
    }

    [Fact]
    public void GroupMemberCountCountsStaffInTheGroup()
    {
        var st = ThreeShiftTwoGroupState();
        var vm = new MagiViewModel { _state = st };

        Assert.Equal(1, vm.GroupMemberCount(0));
        Assert.Equal(1, vm.GroupMemberCount(1));
        Assert.Equal(0, vm.GroupMemberCount(99));
    }

    [Fact]
    public void AllowedShiftsForGroupIntersectsAllMembersCanDo()
    {
        var shifts = new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("A", "A", "", ""), new("B", "B", "", "") };
        var groupShift = new List<IReadOnlyList<int>> { new List<int> { 1, 1, 0 } }; // G0 canDo 休,A only
        var staff = new List<Staff> { new("職員1", 0), new("職員2", 0) };
        var st = MinimalState.Build(shifts: shifts, groupShift: groupShift, staffList: staff);
        var vm = new MagiViewModel { _state = st };

        Assert.Equal(new[] { 0, 1 }, vm.AllowedShiftsForGroup(0).OrderBy(x => x));
    }

    [Fact]
    public void AllowedShiftsForGroupReturnsEmptyForAGroupWithNoMembers()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        Assert.Empty(vm.AllowedShiftsForGroup(99));
    }

    [Fact]
    public void SetGroupRangeWritesAllMembersAndSkipsExisting()
    {
        var staff = new List<Staff> { new("職員1", 0), new("職員2", 0), new("職員3", 0) };
        var st = MinimalState.Build(
            staffList: staff,
            staffRange: new Dictionary<string, Range> { ["1,1"] = new("9", "9") }); // 職員2 already has a personal value
        var vm = new MagiViewModel { _state = st };

        vm.SetGroupRange(0, 1, "2", "4");

        Assert.Equal(new Range("2", "4"), vm._state!.StaffRange["0,1"]);
        Assert.Equal(new Range("9", "9"), vm._state!.StaffRange["1,1"]); // untouched — pre-existing value wins
        Assert.Equal(new Range("2", "4"), vm._state!.StaffRange["2,1"]);
    }

    [Fact]
    public void SetGroupRangeAlsoSetsGroupAptWhenLoEqualsHi()
    {
        var st = MinimalState.Build(staffList: new List<Staff> { new("職員1", 0) });
        var vm = new MagiViewModel { _state = st };

        vm.SetGroupRange(0, 1, "3", "3");

        Assert.Equal("3", vm._state!.GroupShiftApt[0][1]);
    }

    [Fact]
    public void SetGroupRangeClearsAptWhenLoDiffersFromHi()
    {
        var st = MinimalState.Build(
            staffList: new List<Staff> { new("職員1", 0) },
            groupShiftApt: new List<IReadOnlyList<string>> { new List<string> { "", "9" } });
        var vm = new MagiViewModel { _state = st };

        vm.SetGroupRange(0, 1, "2", "4");

        Assert.Equal("", vm._state!.GroupShiftApt[0][1]);
    }

    [Fact]
    public void SetGroupRangeIsANoOpWhenBothBoundsAreBlank()
    {
        var st = MinimalState.Build(staffList: new List<Staff> { new("職員1", 0) });
        var vm = new MagiViewModel { _state = st };

        vm.SetGroupRange(0, 1, "", "  ");

        Assert.Empty(vm._state!.StaffRange);
    }

    [Fact]
    public void ClearGroupRangeAllRemovesEveryMemberRangeRegardlessOfValueAndClearsApt()
    {
        var st = MinimalState.Build(
            groups: new List<Group> { new("G0", "G0"), new("G1", "G1") },
            staffList: new List<Staff> { new("職員1", 0), new("職員2", 0), new("職員3", 1) },
            staffRange: new Dictionary<string, Range> { ["0,1"] = new("2", "4"), ["1,1"] = new("", "1"), ["2,1"] = new("3", "3") },
            groupShiftApt: new List<IReadOnlyList<string>> { new List<string> { "", "3" }, new List<string> { "", "" } });
        var vm = new MagiViewModel { _state = st };

        vm.ClearGroupRangeAll(0, 1);

        Assert.Equal(new[] { "2,1" }, vm._state!.StaffRange.Keys.OrderBy(x => x)); // 別グループの個人値は残る
        Assert.Equal("", vm._state!.GroupShiftApt[0][1]);
        Assert.Equal("G0「A」の個人上下限を全員ぶん「なし」にしました（2名ぶん・「元に戻す」で戻せます）", vm.Ui.OpNotice!.Text);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("[I]") && l.Contains("全員ぶん「なし」にしました（2名ぶん"));
    }

    [Fact]
    public void GroupRangeMemberCountCountsOnlyMembersWithANonBlankRange()
    {
        var st = MinimalState.Build(
            groups: new List<Group> { new("G0", "G0"), new("G1", "G1") },
            staffList: new List<Staff> { new("職員1", 0), new("職員2", 0), new("職員3", 1) },
            staffRange: new Dictionary<string, Range> { ["0,1"] = new("2", "4"), ["1,1"] = new(" ", ""), ["2,1"] = new("3", "3") });
        var vm = new MagiViewModel { _state = st };

        Assert.Equal(1, vm.GroupRangeMemberCount(0, 1));
        Assert.Equal(0, vm.GroupRangeMemberCount(0, 0));
    }

    [Fact]
    public void SetGroupRangeIsANoOpForAGroupWithNoMembers()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        vm.SetGroupRange(99, 1, "2", "4");
        Assert.Empty(vm._state!.StaffRange);
    }

    [Fact]
    public void ClearGroupRangeRemovesOnlyExactlyMatchingEntries()
    {
        var staff = new List<Staff> { new("職員1", 0), new("職員2", 0) };
        var st = MinimalState.Build(
            staffList: staff,
            staffRange: new Dictionary<string, Range>
            {
                ["0,1"] = new("2", "4"), // matches the displayed range -> cleared
                ["1,1"] = new("9", "9"), // an individually-overridden value -> kept
            });
        var vm = new MagiViewModel { _state = st };

        vm.ClearGroupRange(0, 1, "2", "4");

        Assert.False(vm._state!.StaffRange.ContainsKey("0,1"));
        Assert.Equal(new Range("9", "9"), vm._state!.StaffRange["1,1"]);
        Assert.Equal("", vm._state!.GroupShiftApt[0][1]);
        Assert.Equal("G0「A」のグループ上下限を解除しました（1名ぶん・「元に戻す」で戻せます）", vm.Ui.OpNotice!.Text);
    }

    [Fact]
    public void ClearGroupRangeIsANoOpWhenNothingMatches()
    {
        var st = MinimalState.Build(
            staffList: new List<Staff> { new("職員1", 0) },
            staffRange: new Dictionary<string, Range> { ["0,1"] = new("9", "9") });
        var vm = new MagiViewModel { _state = st };

        vm.ClearGroupRange(0, 1, "2", "4"); // displayed (2,4) doesn't match the stored (9,9)

        Assert.Equal(new Range("9", "9"), vm._state!.StaffRange["0,1"]); // untouched
    }

    [Fact]
    public void GroupRangeSummaryIncludesMajorityShareAndSingletonGroupsOnly()
    {
        var groups = new List<Group> { new("G0", "G0"), new("G1", "G1") };
        var staff = new List<Staff>
        {
            new("職員1", 0), new("職員2", 0), new("職員3", 0), // G0: 3 members
            new("職員4", 1), // G1: 1 member (singleton)
        };
        var shifts = new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("A", "A", "", ""), new("B", "B", "", "") };
        var staffRange = new Dictionary<string, Range>
        {
            // shift 1 (A): 2 of 3 G0 members share (2,2) -> majority, included
            ["0,1"] = new("2", "2"),
            ["1,1"] = new("2", "2"),
            ["2,1"] = new("3", "3"),
            // shift 2 (B): all 3 G0 members have distinct values -> no majority (best share=1), excluded
            ["0,2"] = new("1", "1"),
            ["1,2"] = new("2", "2"),
            ["2,2"] = new("3", "3"),
            // G1's sole member on shift 1 -> singleton group, included despite share=1
            ["3,1"] = new("5", "5"),
        };
        var st = MinimalState.Build(groups: groups, staffList: staff, shifts: shifts, staffRange: staffRange);
        var vm = new MagiViewModel { _state = st };

        var rows = vm.GroupRangeSummary();

        Assert.Equal(2, rows.Count);
        var g0Row = Assert.Single(rows, r => r.G == 0);
        Assert.Equal((1, "G0", "A", "2", "2", 3, 2), (g0Row.K, g0Row.GroupName, g0Row.Kigou, g0Row.Lo, g0Row.Hi, g0Row.Members, g0Row.Shared));
        var g1Row = Assert.Single(rows, r => r.G == 1);
        Assert.Equal((1, "G1", "A", "5", "5", 1, 1), (g1Row.K, g1Row.GroupName, g1Row.Kigou, g1Row.Lo, g1Row.Hi, g1Row.Members, g1Row.Shared));
    }

    [Fact]
    public void GroupRangeSummaryReturnsEmptyWithoutLoadedState()
    {
        var vm = new MagiViewModel();
        Assert.Empty(vm.GroupRangeSummary());
    }

    // ===================================================================
    // 集計セルのしきい値 (StaffCellLimits / NeedCellLimits)
    // ===================================================================

    [Fact]
    public void StaffCellLimitsMapsSentinelsToNull()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() }; // no staffRange, no apt configured
        var (lo, hi, apt) = vm.StaffCellLimits(0, 1);
        Assert.Null(lo);
        Assert.Null(hi);
        Assert.Null(apt);
    }

    [Fact]
    public void StaffCellLimitsReturnsConfiguredValues()
    {
        var st = MinimalState.Build(staffRange: new Dictionary<string, Range> { ["0,1"] = new("2", "5") });
        var vm = new MagiViewModel { _state = st };
        var (lo, hi, apt) = vm.StaffCellLimits(0, 1);
        Assert.Equal(2, lo);
        Assert.Equal(5, hi);
    }

    [Fact]
    public void StaffCellLimitsKeepsAnExplicitZeroLowerBound()
    {
        // [2026-09-04 実機報告「個人の下限をゼロに出来ない」] 旧: 0 を未設定扱い＝適用しても「なし」へ戻って見えた。
        var st = MinimalState.Build(staffRange: new Dictionary<string, Range> { ["0,1"] = new("0", "0"), ["1,1"] = new("0", "2") });
        var vm = new MagiViewModel { _state = st };
        Assert.Equal((0, 0), (vm.StaffCellLimits(0, 1).Item1, vm.StaffCellLimits(0, 1).Item2));
        Assert.Equal((0, 2), (vm.StaffCellLimits(1, 1).Item1, vm.StaffCellLimits(1, 1).Item2));
    }

    [Fact]
    public void StaffCellLimitsReturnsNullForOutOfRangeIndices()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        Assert.Equal((null, null, null), vm.StaffCellLimits(99, 0));
    }

    [Fact]
    public void NeedCellLimitsReturnsNullWhenNeitherPatternIsDefined()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        Assert.Null(vm.NeedCellLimits(1, 0));
    }

    [Fact]
    public void NeedCellLimitsUsesTheSingleValueWhenOnlyNeed1IsDefined()
    {
        var st = MinimalState.Build(needDay1: new Dictionary<string, string> { ["1,0"] = "4" });
        var vm = new MagiViewModel { _state = st };
        Assert.Equal((4, 4), vm.NeedCellLimits(1, 0));
    }

    [Fact]
    public void NeedCellLimitsReturnsNullWithoutLoadedState()
    {
        var vm = new MagiViewModel();
        Assert.Null(vm.NeedCellLimits(0, 0));
    }

    // ===================================================================
    // 回数センター (StaffCountRules)
    // ===================================================================

    [Fact]
    public void StaffCountRulesIncludesOnlyCellsWithARangeOrAnAptTarget()
    {
        var shifts = new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("A", "A", "", "") };
        var staff = new List<Staff> { new("職員1", 0) };
        var st = MinimalState.Build(
            shifts: shifts, staffList: staff,
            staffRange: new Dictionary<string, Range> { ["0,1"] = new("2", "5") },
            groupShiftApt: new List<IReadOnlyList<string>> { new List<string> { "3", "" } });
        var vm = new MagiViewModel { _state = st };

        var rows = vm.StaffCountRules();

        Assert.Equal(2, rows.Count); // (i=0,k=0): apt only ; (i=0,k=1): range only
        var restRow = Assert.Single(rows, r => r.K == 0);
        Assert.True(restRow.AptEff >= 0);
        Assert.False(restRow.HasRange);
        var aRow = Assert.Single(rows, r => r.K == 1);
        Assert.True(aRow.HasRange);
        Assert.Equal("2", aRow.Lo);
        Assert.Equal("5", aRow.Hi);
    }

    [Fact]
    public void StaffCountRulesReturnsEmptyWithoutLoadedState()
    {
        var vm = new MagiViewModel();
        Assert.Empty(vm.StaffCountRules());
    }

    // ===================================================================
    // 希望シフト (wishes)
    // ===================================================================

    [Fact]
    public void WishOverridesListsAndOrdersEntriesByStaffThenDay()
    {
        var st = MinimalState.Build(wishes: new Dictionary<string, int> { ["1,0"] = 1, ["0,2"] = 1, ["0,0"] = 1 });
        var vm = new MagiViewModel { _state = st };

        var rows = vm.WishOverrides();

        Assert.Equal(new[] { (0, 0), (0, 2), (1, 0) }, rows.Select(r => (r.I, r.J)));
    }

    [Fact]
    public void SetWishWritesTheEntry()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        vm.SetWish(0, 1, 1);
        Assert.Equal(1, vm._state!.Wishes["0,1"]);
    }

    [Fact]
    public void RemoveWishDeletesTheEntry()
    {
        var st = MinimalState.Build(wishes: new Dictionary<string, int> { ["0,1"] = 1 });
        var vm = new MagiViewModel { _state = st };
        vm.RemoveWish(0, 1);
        Assert.False(vm._state!.Wishes.ContainsKey("0,1"));
    }

    [Fact]
    public void SetNeedDaysForDaysWritesBothSidesAndBlankSideRestoresTheDefault()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        vm.SetNeedDaysForDays(1, new[] { 0, 2 }, "2", "3");
        Assert.Equal(new Dictionary<string, string> { ["1,0"] = "2", ["1,2"] = "2" }, vm._state!.NeedDay1);
        Assert.Equal(new Dictionary<string, string> { ["1,0"] = "3", ["1,2"] = "3" }, vm._state!.NeedDay2);
        vm.SetNeedDaysForDays(1, new[] { 0 }, "", "4");
        Assert.False(vm._state!.NeedDay1.ContainsKey("1,0"));
        Assert.Equal("4", vm._state!.NeedDay2["1,0"]);
        vm.SetNeedDaysForDays(9, new[] { 0 }, "1", "");
        Assert.Equal(1, vm._state!.NeedDay1.Count);
    }

    [Fact]
    public void ClearNeedDaysForDaysRemovesOnlyTheGivenDaysAndIsANoOpWhenNothingChanges()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        vm.SetNeedDaysForDays(1, new[] { 0, 2, 4 }, "2", "");
        var before = vm._state;
        vm.ClearNeedDaysForDays(1, new[] { 5 });
        Assert.Same(before, vm._state);
        vm.ClearNeedDaysForDays(1, new[] { 0, 4 });
        Assert.Equal(new Dictionary<string, string> { ["1,2"] = "2" }, vm._state!.NeedDay1);
    }

    [Fact]
    public void SetWishesForDaysAppliesToASingleStaffMemberAcrossTheGivenDays()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        vm.SetWishesForDays(0, new[] { 1, 3 }, 1);
        Assert.Equal(new Dictionary<string, int> { ["0,1"] = 1, ["0,3"] = 1 }, vm._state!.Wishes);
    }

    [Fact]
    public void SetWishesForDaysAppliesToAllStaffWhenStaffIndexIsNull()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() }; // 2 default staff
        vm.SetWishesForDays(null, new[] { 0 }, 1);
        Assert.Equal(new Dictionary<string, int> { ["0,0"] = 1, ["1,0"] = 1 }, vm._state!.Wishes);
    }

    [Fact]
    public void SetWishesForDaysIsANoOpWithNoDaysOrAnInvalidShift()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        vm.SetWishesForDays(0, Array.Empty<int>(), 1);
        vm.SetWishesForDays(0, new[] { 0 }, 99);
        Assert.Empty(vm._state!.Wishes);
    }

    [Fact]
    public void ClearWishesForDaysRemovesOnlyTheGivenDays()
    {
        var st = MinimalState.Build(wishes: new Dictionary<string, int> { ["0,0"] = 1, ["0,1"] = 1 });
        var vm = new MagiViewModel { _state = st };

        vm.ClearWishesForDays(0, new[] { 0 });

        Assert.False(vm._state!.Wishes.ContainsKey("0,0"));
        Assert.True(vm._state!.Wishes.ContainsKey("0,1"));
        Assert.Equal("職員Aさんの 12/1(月) の希望を1件消しました", vm.Ui.OpNotice!.Text);
    }

    [Fact]
    public void ClearWishesForDaysWithNothingToClearSaysSoWithoutAnUndoStep()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(wishes: new Dictionary<string, int> { ["0,1"] = 1 }), _currentSchedule = MinimalState.BuildSchedule() };

        vm.ClearWishesForDays(null, new[] { 3 });

        Assert.Single(vm._state!.Wishes);
        Assert.Equal(0, vm.UndoStackCount);
        Assert.False(vm.Ui.MessageIsError);
        Assert.Equal("全員の 12/4(木) に消す希望はありませんでした", vm.Ui.Message);
        Assert.Null(vm.Ui.OpNotice);
    }

    [Fact]
    public void SetWishesForDaysThatChangeNothingAreANoOp()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(wishes: new Dictionary<string, int> { ["0,0"] = 1 }), _currentSchedule = MinimalState.BuildSchedule() };

        vm.SetWishesForDays(0, new[] { 0 }, 1);

        Assert.Equal(0, vm.UndoStackCount);
        Assert.False(vm.Ui.MessageIsError);
        Assert.Equal("職員Aさんの 12/1(月) には「A」の希望がすでに入っています（1件・変更なし）", vm.Ui.Message);
    }

    private static MagiState WithExtWishDays(MagiState st, params string[] days) =>
        st with { ExtWishes = new List<ExtWish> { new(0, days, new[] { "A" }) } };

    [Fact]
    public void SetWishesForDaysOnlyOnExtendedWishDaysAreRefused()
    {
        var vm = new MagiViewModel { _state = WithExtWishDays(MinimalState.Build(), "2025-12-01", "2025-12-02"), _currentSchedule = MinimalState.BuildSchedule() };

        vm.SetWishesForDays(0, new[] { 0, 1 }, 1);

        Assert.Empty(vm._state!.Wishes);
        Assert.Equal(0, vm.UndoStackCount);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Equal("職員Aさんの 12/1〜12/2 は拡張希望の指定日なので、「A」の希望は入れられません（2件・変更なし）。拡張希望を消すと入れられます（条件タブの「月次条件」の『希望シフト登録』）", vm.Ui.Message);
    }

    [Fact]
    public void SetWishesForDaysSkippingExtendedWishDaysSaysSoInAnUndoableNotice()
    {
        var vm = new MagiViewModel { _state = WithExtWishDays(MinimalState.Build(), "2025-12-02"), _currentSchedule = MinimalState.BuildSchedule() };

        vm.SetWishesForDays(0, new[] { 0, 1 }, 1);

        Assert.Equal(new Dictionary<string, int> { ["0,0"] = 1 }, vm._state!.Wishes);
        Assert.Equal("職員Aさんの 12/1〜12/2 に「A」の希望を1件入れました（拡張希望の指定日の1件は入れていません）", vm.Ui.OpNotice!.Text);
        vm.UndoNotice(vm.Ui.OpNotice);   // 通知は一括で積んだ段に結ぶ
        Assert.Empty(vm._state!.Wishes);
    }

    [Fact]
    public void ClearAllWishesRemovesEverything()
    {
        var st = MinimalState.Build(wishes: new Dictionary<string, int> { ["0,0"] = 1, ["1,1"] = 1 });
        var vm = new MagiViewModel { _state = st };
        vm.ClearAllWishes();
        Assert.Empty(vm._state!.Wishes);
    }

    [Fact]
    public void ClearAllWishesIsANoOpWhenAlreadyEmpty()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        vm.ClearAllWishes();
        Assert.Equal(0, vm.UndoStackCount); // ApplyStructure was never reached
    }

    // ===================================================================
    // シフトの表示色
    // ===================================================================

    [Fact]
    public void ShiftColorListResolvesPaletteColorsByPositionWhenUnset()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() }; // 休=idx0, A=idx1, no overrides
        var colors = vm.ShiftColorList();
        Assert.Equal("#E59B96", colors[0].Hex);
        Assert.False(colors[0].Custom);
        Assert.Equal("#74BEB0", colors[1].Hex);
        Assert.False(colors[1].Custom);
    }

    [Fact]
    public void ShiftColorListPrefersAnExplicitOverride()
    {
        var st = MinimalState.Build(shiftColors: new Dictionary<string, string> { ["休"] = "#123456" });
        var vm = new MagiViewModel { _state = st };
        var colors = vm.ShiftColorList();
        Assert.Equal("#123456", colors[0].Hex);
        Assert.True(colors[0].Custom);
    }

    [Fact]
    public void SetShiftColorWritesTheOverride()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        vm.SetShiftColor("休", " #abcdef ");
        Assert.Equal("#abcdef", vm._state!.ShiftColors["休"]);
    }

    [Fact]
    public void ResetShiftColorRemovesTheOverride()
    {
        var st = MinimalState.Build(shiftColors: new Dictionary<string, string> { ["休"] = "#123456" });
        var vm = new MagiViewModel { _state = st };
        vm.ResetShiftColor("休");
        Assert.False(vm._state!.ShiftColors.ContainsKey("休"));
    }

    [Theory]
    [InlineData("__vio__")]
    [InlineData("__vioSoft__")]
    public void ViolationColorSettersUseTheReservedKeys(string reservedKey)
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        if (reservedKey == "__vio__") vm.SetViolationColor("#ff0000"); else vm.SetViolationSoftColor("#ff0000");
        Assert.Equal("#ff0000", vm._state!.ShiftColors[reservedKey]);

        if (reservedKey == "__vio__") vm.ResetViolationColor(); else vm.ResetViolationSoftColor();
        Assert.False(vm._state!.ShiftColors.ContainsKey(reservedKey));
    }

    [Fact]
    public void ViolationFamilyColorSettersUseAPerFamilyReservedKey()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        vm.SetViolationFamilyColor("c3n", "#ff0000");
        Assert.Equal("#ff0000", vm._state!.ShiftColors["__vioFam_c3n__"]);
        vm.ResetViolationFamilyColor("c3n");
        Assert.False(vm._state!.ShiftColors.ContainsKey("__vioFam_c3n__"));
    }

    // ===================================================================
    // 見直し候補メモ（state 非保存・UI のみ）
    // ===================================================================

    [Fact]
    public void AddReviewMemoAppendsTrimmedTextWithoutRequiringLoadedState()
    {
        var vm = new MagiViewModel(); // no _state at all
        vm.AddReviewMemo("  基本ルールの見直し候補  ");
        Assert.Equal(new[] { "基本ルールの見直し候補" }, vm.Ui.ReviewMemos);
        Assert.Equal("見直し候補に追加しました（条件タブ＞年間マスター・1件）", vm.Ui.Message);
    }

    [Fact]
    public void AddReviewMemoIgnoresBlankText()
    {
        var vm = new MagiViewModel();
        vm.AddReviewMemo("   ");
        Assert.Empty(vm.Ui.ReviewMemos);
    }

    [Fact]
    public void RemoveReviewMemoDeletesByIndexAndIgnoresOutOfRange()
    {
        var vm = new MagiViewModel();
        vm.AddReviewMemo("A");
        vm.AddReviewMemo("B");

        vm.RemoveReviewMemo(0);
        Assert.Equal(new[] { "B" }, vm.Ui.ReviewMemos);

        vm.RemoveReviewMemo(99); // out of range — no-op, no throw
        Assert.Equal(new[] { "B" }, vm.Ui.ReviewMemos);
    }

    // ===================================================================
    // 制約CRUD (cons1..cons42s)
    // ===================================================================

    [Fact]
    public void ConstraintFamiliesFormatsCons1Cons2Cons41AndCons42Rows()
    {
        var st = MinimalState.Build(
            cons1: new List<C1Row> { new("5", "休", "2") },
            cons2: new List<C2Row> { new("A", "3") },
            cons41: new List<C41Row> { new("G0", "A", "1", "3") },
            cons42: new List<C42Row> { new("GX", "GY", "SX", "SY") });
        var vm = new MagiViewModel { _state = st };

        var families = vm.ConstraintFamilies().ToDictionary(f => f.Key);

        Assert.Equal(new[] { "休   5日で2回以上" }, families["cons1"].Rows);
        Assert.Equal(new[] { "A   合計3回以上" }, families["cons2"].Rows);
        Assert.Equal(new[] { "G0・A   1〜3" }, families["cons41"].Rows);
        Assert.Equal(new[] { "GXのSX ✕ GYのSY" }, families["cons42"].Rows);
    }

    [Fact]
    public void ConstraintFamiliesJoinsCons3PatternsAndFallsBackToAnEmptyMarker()
    {
        var st = MinimalState.Build(
            cons3: new List<C3Row> { new(new List<string> { "休", "A", "B" }) },
            cons3n: new List<C3Row> { new(new List<string> { "", "" }) }); // no non-blank tokens
        var vm = new MagiViewModel { _state = st };

        var families = vm.ConstraintFamilies().ToDictionary(f => f.Key);

        Assert.Equal(new[] { "休 -> A -> B" }, families["cons3"].Rows);
        Assert.Equal(new[] { "(空)" }, families["cons3n"].Rows);
    }

    [Fact]
    public void ConstraintFamiliesReturnsEmptyWithoutLoadedState()
    {
        var vm = new MagiViewModel();
        Assert.Empty(vm.ConstraintFamilies());
    }

    [Fact]
    public void SkillConstraintFamiliesFormatsCons41sAndCons42sRows()
    {
        var st = MinimalState.Build(
            cons41s: new List<C41Row> { new("SkillA", "A", "1", "2") },
            cons42s: new List<C42Row> { new("SkillA", "SkillB", "X", "Y") });
        var vm = new MagiViewModel { _state = st };

        var families = vm.SkillConstraintFamilies().ToDictionary(f => f.Key);

        Assert.Equal(new[] { "SkillA・A   1〜2" }, families["cons41s"].Rows);
        Assert.Equal(new[] { "SkillAのX ✕ SkillBのY" }, families["cons42s"].Rows);
    }

    /// <summary>[3.720.0 C-2] 希望の前日に禁止（Kotlin addCons3w／updateConstraint／removeConstraint／ConstraintsView の cons3w と同値）。</summary>
    [Fact]
    public void Cons3wListsAddsUpdatesAndRemovesRows()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        vm.AddCons3w("A", "休");
        Assert.Equal(new[] { new C3wRow("A", "休") }, vm._state!.Cons3w);
        Assert.Equal(new[] { "A の希望の前日は 休 禁止" }, vm.ConstraintFamilies().Single(f => f.Key == "cons3w").Rows);
        Assert.Equal(new[] { "A", "休" }, vm.ConstraintRowValues("cons3w", 0));

        vm.UpdateConstraint("cons3w", 0, new[] { "休", "A" });
        Assert.Equal(new[] { new C3wRow("休", "A") }, vm._state!.Cons3w);

        vm.RemoveConstraint("cons3w", 0);
        Assert.Empty(vm._state!.Cons3w!);
    }

    /// <summary>指定シフト以外の日（Kotlin addConsFreeDay／updateConstraint／removeConstraint／ConstraintsView の consFreeDay と同値、Android 3.727.146）。</summary>
    [Fact]
    public void ConsFreeDayListsAddsUpdatesAndRemovesRows()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        var g = vm._state!.Groups[0].Kigou;
        vm.AddConsFreeDay(g, new[] { "休", " A ", "休" }, " 毎週 ", " 1 ");
        Assert.Equal(new[] { new FreeDayRow(g, new List<string> { "休", "A" }, "毎週", "1") }, vm._state!.ConsFreeDay);
        Assert.Equal(new[] { $"{g}：毎週に 休・A 以外を1日以上" }, vm.ConstraintFamilies().Single(f => f.Key == "consFreeDay").Rows);
        Assert.Equal(new[] { g, "休・A", "毎週", "1" }, vm.ConstraintRowValues("consFreeDay", 0));
        vm.AddConsFreeDay(g, new[] { "休", "A" }, "毎週", "01");
        Assert.Single(vm._state!.ConsFreeDay!);
        Assert.NotNull(vm.ConstraintInputError("consFreeDay", new[] { g, "休・A", "毎週", "1" }));
        Assert.Null(vm.ConstraintInputError("consFreeDay", new[] { g, "休・A", "毎週", "1" }, editIndex: 0));
        Assert.Contains("期間は", vm.ConstraintInputError("consFreeDay", new[] { g, "休", "来週", "1" })!);
        Assert.Contains("ありません", vm.ConstraintInputError("consFreeDay", new[] { g, "休・X", "毎週", "1" })!);
        Assert.Contains("1 以上", vm.ConstraintInputError("consFreeDay", new[] { g, "休", "毎週", "0" })!);
        vm.UpdateConstraint("consFreeDay", 0, new[] { g, "A", "1-3", "2" });
        Assert.Equal(new[] { new FreeDayRow(g, new List<string> { "A" }, "1-3", "2") }, vm._state!.ConsFreeDay);
        vm.RemoveConstraint("consFreeDay", 0);
        Assert.Empty(vm._state!.ConsFreeDay!);
    }

    /// <summary>全員がそろう日（Kotlin addConsAllHands／updateConstraint／removeConstraint／ConstraintsView の consAllHands と同値、Android 3.727.156）。</summary>
    [Fact]
    public void ConsAllHandsListsAddsUpdatesAndRemovesRows()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        var g = vm._state!.Groups[0].Kigou;
        vm.AddConsAllHands(g, new[] { "休", " A ", "休" }, " 毎週 ", " 1 ");
        Assert.Equal(new[] { new AllHandsRow(g, new List<string> { "休", "A" }, "毎週", "1") }, vm._state!.ConsAllHands);
        Assert.Equal(new[] { $"{g}：毎週に全員が 休・A 以外の日を1日以上" }, vm.ConstraintFamilies().Single(f => f.Key == "consAllHands").Rows);
        Assert.Equal(new[] { g, "休・A", "毎週", "1" }, vm.ConstraintRowValues("consAllHands", 0));
        vm.AddConsAllHands(g, new[] { "休", "A" }, "毎週", "01");
        Assert.Single(vm._state!.ConsAllHands!);
        Assert.NotNull(vm.ConstraintInputError("consAllHands", new[] { g, "休・A", "毎週", "1" }));
        Assert.Null(vm.ConstraintInputError("consAllHands", new[] { g, "休・A", "毎週", "1" }, editIndex: 0));
        Assert.Contains("期間は", vm.ConstraintInputError("consAllHands", new[] { g, "休", "来週", "1" })!);
        Assert.Contains("ありません", vm.ConstraintInputError("consAllHands", new[] { g, "休・X", "毎週", "1" })!);
        Assert.Contains("1 以上", vm.ConstraintInputError("consAllHands", new[] { g, "休", "毎週", "0" })!);
        vm.UpdateConstraint("consAllHands", 0, new[] { g, "A", "1-3", "2" });
        Assert.Equal(new[] { new AllHandsRow(g, new List<string> { "A" }, "1-3", "2") }, vm._state!.ConsAllHands);
        vm.RemoveConstraint("consAllHands", 0);
        Assert.Empty(vm._state!.ConsAllHands!);
    }

    /// <summary>シフトの間隔（Kotlin addConsGap／updateConstraint／removeConstraint／ConstraintsView の consGap と同値、Android 3.727.109）。</summary>
    [Fact]
    public void ConsGapListsAddsUpdatesAndRemovesRows()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        vm.AddConsGap("A", " 5 ");
        Assert.Equal(new[] { new GapRow("A", "5") }, vm._state!.ConsGap);
        Assert.Equal(new[] { "A   次まで5日以上空ける" }, vm.ConstraintFamilies().Single(f => f.Key == "consGap").Rows);
        Assert.Equal(new[] { "A", "5" }, vm.ConstraintRowValues("consGap", 0));
        Assert.Equal(1, vm.GetSetupCounts().Constraints);

        vm.UpdateConstraint("consGap", 0, new[] { "休", "3" });
        Assert.Equal(new[] { new GapRow("休", "3") }, vm._state!.ConsGap);

        vm.RemoveConstraint("consGap", 0);
        Assert.Empty(vm._state!.ConsGap!);
    }

    [Fact]
    public void ConsGapRejectsDuplicatesShortGapsAndUnknownSymbols()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        vm.AddConsGap("A", "5");
        var undo = vm.UndoStackCount;
        vm.AddConsGap("A", "05");
        Assert.Single(vm._state!.ConsGap!);
        Assert.Equal(undo, vm.UndoStackCount);
        Assert.True(vm.Ui.MessageIsError);
        Assert.NotNull(vm.ConstraintInputError("consGap", new[] { "A", "5" }));
        Assert.Null(vm.ConstraintInputError("consGap", new[] { "A", "5" }, editIndex: 0));
        Assert.Contains("ありません", vm.ConstraintInputError("consGap", new[] { "X", "4" })!);
        Assert.Contains("3 以上", vm.ConstraintInputError("consGap", new[] { "A", "2" })!);
        Assert.Contains("3〜7", vm.ConstraintInputError("consGap", new[] { "A", "8" })!);
        Assert.NotNull(vm.ConstraintInputError("consGap", new[] { "A", "x" }));
        Assert.NotNull(vm.ConstraintInputError("consGap", new[] { "A", "" }));
        Assert.Null(vm.ConstraintInputError("consGap", new[] { "A", "7" }));
        vm.RemoveConstraint("consGap", 5);
        Assert.Single(vm._state!.ConsGap!);
        Assert.Null(vm.ConstraintRowValues("consGap", -1));
    }

    [Fact]
    public void Cons3wRejectsDuplicatesAndUnknownSymbols()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        vm.AddCons3w("A", "休");
        var undo = vm.UndoStackCount;
        vm.AddCons3w("A", "休");
        Assert.Single(vm._state!.Cons3w!);
        Assert.Equal(undo, vm.UndoStackCount);
        Assert.True(vm.Ui.MessageIsError);
        Assert.NotNull(vm.ConstraintInputError("cons3w", new[] { "A", "休" }));
        Assert.Contains("ありません", vm.ConstraintInputError("cons3w", new[] { "X", "休" })!);
        Assert.NotNull(vm.ConstraintInputError("cons3w", new[] { "A", "" }));
        Assert.Null(vm.ConstraintInputError("cons3w", new[] { "休", "A" }));
        vm.RemoveConstraint("cons3w", 5);
        Assert.Single(vm._state!.Cons3w!);
        Assert.Null(vm.ConstraintRowValues("cons3w", -1));
    }

    [Fact]
    public void AddCons3TruncatesAtTheFirstBlankAndCapsAtFiveTokens()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };

        vm.AddCons3("cons3", new[] { "休", "A", "", "", "" }); // stops at the blank -> ["休","A"]

        Assert.Equal(new[] { "休", "A" }, vm._state!.Cons3[0].Pattern);
    }

    [Fact]
    public void AddCons3CapsAtFiveTokensWhenThereIsNoBlank()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };

        vm.AddCons3("cons3n", new[] { "A", "B", "C", "D", "E", "F", "G" });

        Assert.Equal(new[] { "A", "B", "C", "D", "E" }, vm._state!.Cons3n[0].Pattern);
    }

    [Fact]
    public void AddCons3IsANoOpWhenThePatternIsAllBlank()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        vm.AddCons3("cons3", new[] { "", "" });
        Assert.Empty(vm._state!.Cons3);
    }

    [Fact]
    public void AddCons3IsANoOpForAnUnknownFamily()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        vm.AddCons3("cons3-bogus", new[] { "A" });
        Assert.Equal(0, vm.UndoStackCount);
    }

    [Fact]
    public void RemoveConstraintDeletesByIndexAndShiftsSubsequentRows()
    {
        var st = MinimalState.Build(cons1: new List<C1Row> { new("5", "休", "1"), new("6", "A", "2") });
        var vm = new MagiViewModel { _state = st };

        vm.RemoveConstraint("cons1", 0);

        var remaining = Assert.Single(vm._state!.Cons1);
        Assert.Equal(new C1Row("6", "A", "2"), remaining);
        // 消した行を通知で名指しする（見出しの括弧書きは落とし、行の空白は 1 つに詰める）。
        Assert.Equal("期間の制約の行を削除しました（休 5日で1回以上）", vm.Ui.OpNotice!.Text);
    }

    [Fact]
    public void RemoveConstraintIgnoresAnOutOfRangeIndex()
    {
        var st = MinimalState.Build(cons1: new List<C1Row> { new("5", "休", "1") });
        var vm = new MagiViewModel { _state = st };

        vm.RemoveConstraint("cons1", 5);

        Assert.Single(vm._state!.Cons1);
        Assert.Equal(0, vm.UndoStackCount);
    }

    [Fact]
    public void RemoveConstraintIgnoresAnUnknownFamily()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        vm.RemoveConstraint("cons-bogus", 0);
        Assert.Equal(0, vm.UndoStackCount);
    }

    [Fact]
    public void ConstraintRowValuesReturnsNullForNegativeIndexInEveryFamily()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(cons1: new List<C1Row> { new("5", "休", "2") }) };
        foreach (var fam in new[] { "cons1", "cons2", "cons3", "cons3n", "cons3m", "cons3mn", "cons41", "cons42", "cons41s", "cons42s" })
            Assert.Null(vm.ConstraintRowValues(fam, -1));
    }

    [Fact]
    public void ConstraintInputErrorRejectsNonNumericOutOfOrderAndUnknownSymbols()
    {
        // 既定フィクスチャ: シフト 休/A、群 G0、期間 7 日、スキル群なし。
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        Assert.Null(vm.ConstraintInputError("cons1", new[] { "5", "休", "1" }));
        Assert.Contains("整数", vm.ConstraintInputError("cons1", new[] { "abc", "休", "1" })!);
        Assert.Contains("以下", vm.ConstraintInputError("cons1", new[] { "3", "休", "5" })!);
        Assert.Contains("期間", vm.ConstraintInputError("cons1", new[] { "20", "休", "1" })!);
        Assert.Contains("ありません", vm.ConstraintInputError("cons1", new[] { "5", "X", "1" })!);
        Assert.Contains("整数", vm.ConstraintInputError("cons2", new[] { "A", "-10" })!);
        Assert.Contains("どちらか", vm.ConstraintInputError("cons41", new[] { "G0", "A", "", "" })!);   // 両方空欄は評価されない
        Assert.Null(vm.ConstraintInputError("cons41", new[] { "G0", "A", "", "2" }));
        Assert.Contains("1 以上", vm.ConstraintInputError("cons2", new[] { "A", "0" })!);   // 合計0は必ず満たす＝意味の無い行
        Assert.Contains("下限は上限以下", vm.ConstraintInputError("cons41", new[] { "G0", "A", "20", "3" })!);
        Assert.Contains("ありません", vm.ConstraintInputError("cons41", new[] { "ZZ", "A", "1", "2" })!);
        Assert.Contains("ありません", vm.ConstraintInputError("cons41s", new[] { "G0", "A", "1", "" })!); // スキル群は未定義
        Assert.Contains("ありません", vm.ConstraintInputError("cons3n", new[] { "A", "Q", "", "", "" })!);
        Assert.Null(vm.ConstraintInputError("cons3n", new[] { "A", "休", "", "", "" }));
        Assert.Contains("ありません", vm.ConstraintInputError("cons42", new[] { "G0", "A", "G0", "Q" })!);
        Assert.NotNull(new MagiViewModel().ConstraintInputError("cons1", new[] { "5", "休", "1" }));
    }

    [Fact]
    public void ConstraintRowValuesReturnsFieldsInTheDocumentedOrderForEachFamily()
    {
        var st = MinimalState.Build(
            cons1: new List<C1Row> { new("5", "休", "2") },
            cons2: new List<C2Row> { new("A", "3") },
            cons41: new List<C41Row> { new("G0", "A", "1", "3") },
            cons42: new List<C42Row> { new("GA", "GB", "SA", "SB") },
            cons3: new List<C3Row> { new(new List<string> { "休", "A" }) });
        var vm = new MagiViewModel { _state = st };

        Assert.Equal(new[] { "5", "休", "2" }, vm.ConstraintRowValues("cons1", 0));
        Assert.Equal(new[] { "A", "3" }, vm.ConstraintRowValues("cons2", 0));
        Assert.Equal(new[] { "G0", "A", "1", "3" }, vm.ConstraintRowValues("cons41", 0));
        Assert.Equal(new[] { "GA", "SA", "GB", "SB" }, vm.ConstraintRowValues("cons42", 0));
        Assert.Equal(new[] { "休", "A" }, vm.ConstraintRowValues("cons3", 0));
        Assert.Null(vm.ConstraintRowValues("cons1", 99));
        Assert.Null(vm.ConstraintRowValues("cons-bogus", 0));
    }

    [Fact]
    public void UpdateConstraintCons42RoundTripsFieldOrderCorrectly()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        vm.AddCons42("GA", "GB", "SX", "SY");

        var values = vm.ConstraintRowValues("cons42", 0)!;
        Assert.Equal(new[] { "GA", "SX", "GB", "SY" }, values);

        vm.UpdateConstraint("cons42", 0, values);

        Assert.Equal(new C42Row("GA", "GB", "SX", "SY"), vm._state!.Cons42[0]);
        Assert.Equal(values, vm.ConstraintRowValues("cons42", 0));
    }

    [Fact]
    public void UpdateConstraintCons1ReplacesTheRowInPlace()
    {
        var st = MinimalState.Build(cons1: new List<C1Row> { new("5", "休", "1"), new("6", "A", "2") });
        var vm = new MagiViewModel { _state = st };

        vm.UpdateConstraint("cons1", 1, new[] { "9", "A", "4" });

        Assert.Equal(new C1Row("5", "休", "1"), vm._state!.Cons1[0]); // untouched
        Assert.Equal(new C1Row("9", "A", "4"), vm._state!.Cons1[1]);
    }

    [Fact]
    public void UpdateConstraintCons3ReNormalizesThePattern()
    {
        var st = MinimalState.Build(cons3: new List<C3Row> { new(new List<string> { "休", "A" }) });
        var vm = new MagiViewModel { _state = st };

        vm.UpdateConstraint("cons3", 0, new[] { "B", "C", "", "" }); // trailing blanks end the pattern

        Assert.Equal(new[] { "B", "C" }, vm._state!.Cons3[0].Pattern);
    }

    /// <summary>[Android editors 取りこぼし] 途中に空欄のある並び（1番目=A, 2番目=空, 3番目=休）は黙って切らずに断る
    /// （切ると「A だけ」の禁止＝全日禁止になりうる。CSV 取込は同じ形を形式エラーにする）。</summary>
    [Fact]
    public void AddAndUpdateCons3RejectAPatternWithABlankInTheMiddle()
    {
        var st = MinimalState.Build(cons3n: new List<C3Row> { new(new List<string> { "休", "A" }) });
        var vm = new MagiViewModel { _state = st };

        vm.AddCons3("cons3n", new[] { "A", "", "休" });
        Assert.Single(vm._state!.Cons3n);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("途中に空欄", vm.Ui.Message);

        vm.UpdateConstraint("cons3n", 0, new[] { "", "A" });   // 1番目が空で後ろがある（旧 C#: 入力検査を通って黙って捨てた）
        Assert.Equal(new[] { "休", "A" }, vm._state!.Cons3n[0].Pattern);
        Assert.Equal(0, vm.UndoStackCount);
        Assert.Contains("途中に空欄", vm.ConstraintInputError("cons3n", new[] { "", "A", "", "", "" })!);
    }

    /// <summary>[Android editors-2] 1つだけの並びは受け付ける（意味論は不変）が、X→X と読めないよう「X（1つだけ）」と出し、
    /// 禁止の並びでは全日禁止になることを添える。</summary>
    [Fact]
    public void SingleShiftPatternIsShownAsOneShiftWithANoteForForbidden()
    {
        var st = MinimalState.Build(
            cons3: new List<C3Row> { new(new List<string> { "A" }) },
            cons3n: new List<C3Row> { new(new List<string> { "A" }) });
        var vm = new MagiViewModel { _state = st };
        var fams = vm.ConstraintFamilies();

        Assert.Equal("A（1つだけ）", fams.Single(f => f.Key == "cons3").Rows[0]);
        Assert.Contains("A（1つだけ）", fams.Single(f => f.Key == "cons3n").Rows[0]);
        Assert.Contains("A をどの日にも置けなくします", fams.Single(f => f.Key == "cons3n").Rows[0]);
        Assert.Equal(MagiViewModel.SingleForbiddenNote("A"), vm.SeqSingleNote("cons3n", new[] { "A", "", "", "", "" }));
        Assert.Null(vm.SeqSingleNote("cons3", new[] { "A", "", "", "", "" }));
        Assert.Null(vm.SeqSingleNote("cons3n", new[] { "A", "休", "", "", "" }));
    }

    /// <summary>[Android MagiConstraintsViewTest.gapInsideThePatternIsDetected の移植]</summary>
    [Fact]
    public void GapInsideThePatternIsDetected()
    {
        Assert.True(MagiViewModel.SeqHasGap(new[] { "A", "", "B", "", "" }));
        Assert.True(MagiViewModel.SeqHasGap(new[] { "", "B", "", "", "" }));   // 1番目が空で後ろがある
        Assert.False(MagiViewModel.SeqHasGap(new[] { "A", "B", "", "", "" }));  // 末尾の空欄は切れ目ではない
        Assert.False(MagiViewModel.SeqHasGap(new[] { "A", "", "", "", "" }));   // 1つだけの並びは受け付ける
        Assert.False(MagiViewModel.SeqHasGap(new[] { "", "", "", "", "" }));
    }

    /// <summary>[Android MagiConstraintsViewTest.duplicateRowIsDetectedWithinTheFamily の移植] 同じ値の行は違反が2倍に数えられる＝入口で止める。
    /// 数値の 05 と 5 は同じ、自分自身（変更時）は除く。</summary>
    [Fact]
    public void DuplicateRowIsDetectedWithinTheFamily()
    {
        var st = MinimalState.Build(
            cons1: new List<C1Row> { new("5", "休", "1") },
            cons42: new List<C42Row> { new("A", "B", "Dﾃ", "Dﾃ") });
        Assert.True(MagiViewModel.RowDuplicate(st, "cons1", new[] { "5", "休", "1" }));
        Assert.True(MagiViewModel.RowDuplicate(st, "cons1", new[] { " 05", "休", "1 " }));   // 数値の前ゼロ・前後の空白は同じ
        Assert.False(MagiViewModel.RowDuplicate(st, "cons1", new[] { "5", "休", "1" }, excludeIndex: 0));   // 自分自身は除く
        Assert.False(MagiViewModel.RowDuplicate(st, "cons1", new[] { "5", "休", "2" }));
        Assert.True(MagiViewModel.RowDuplicate(st, "cons42", new[] { "A", "Dﾃ", "B", "Dﾃ" }));   // 画面の入力順（g1,s1,g2,s2）で比べる
        Assert.False(MagiViewModel.RowDuplicate(st, "cons2", new[] { "5", "休", "1" }));   // 別の族とは比べない
    }

    /// <summary>[Android MagiConstraintsViewTest.duplicateIsDetectedAcrossFamilies / patternIsNormalizedBeforeComparing の移植]</summary>
    [Fact]
    public void SeqDuplicateIsDetectedAcrossFamiliesAfterNormalizing()
    {
        var st = MinimalState.Build(cons3n: new List<C3Row> { new(new List<string> { "A", "B" }) });
        Assert.Equal("禁止の並び", MagiViewModel.SeqDuplicateOf(st, "cons3mn", new[] { "A", "B" }));
        Assert.Equal("禁止の並び", MagiViewModel.SeqDuplicateOf(st, "cons3n", new[] { "A", "B" }));
        Assert.Null(MagiViewModel.SeqDuplicateOf(st, "cons3n", new[] { "A", "B" }, excludeIndex: 0));
        Assert.Null(MagiViewModel.SeqDuplicateOf(st, "cons3n", new[] { "A", "C" }));
        Assert.Null(MagiViewModel.SeqDuplicateOf(st, "cons3n", new[] { "", "B" }));
        Assert.Equal(new List<string> { "A", "B" }, MagiViewModel.NormalizeSeq(new[] { " A ", "B", "", "X" }));
    }

    /// <summary>[Android editors-15] 同じ条件の行は画面経由では足せない（既存の重複は消さない＝エンジンも dedup しない）。</summary>
    [Fact]
    public void AddingOrEditingIntoAnExactDuplicateRowIsRefused()
    {
        var st = MinimalState.Build(
            cons1: new List<C1Row> { new("5", "休", "1"), new("3", "A", "1") },
            cons3n: new List<C3Row> { new(new List<string> { "A", "休" }) });
        var vm = new MagiViewModel { _state = st };

        vm.AddCons1("05", "休", "1");
        Assert.Equal(2, vm._state!.Cons1.Count);
        Assert.Equal("「期間の制約」に同じ条件の行がすでにあるため、追加しませんでした（今ある行がそのまま使われます）", vm.Ui.Message);
        Assert.Contains("同じ条件", vm.ConstraintInputError("cons1", new[] { "5", "休", "1" })!);
        Assert.Null(vm.ConstraintInputError("cons1", new[] { "5", "休", "1" }, editIndex: 0));   // 変更で自分自身は除く

        vm.UpdateConstraint("cons1", 1, new[] { "5", "休", "1" });
        Assert.Equal(new C1Row("3", "A", "1"), vm._state!.Cons1[1]);

        vm.AddCons3("cons3mn", new[] { "A", "休" });   // 族をまたいでも同じ並び
        Assert.Empty(vm._state!.Cons3mn);
        Assert.Contains("禁止の並び", vm.Ui.Message);
        Assert.Equal(0, vm.UndoStackCount);
    }

    [Fact]
    public void UpdateConstraintIsANoOpForAnOutOfRangeIndexOrUnknownFamily()
    {
        var st = MinimalState.Build(cons1: new List<C1Row> { new("5", "休", "1") });
        var vm = new MagiViewModel { _state = st };

        vm.UpdateConstraint("cons1", 5, new[] { "1", "2", "3" });
        vm.UpdateConstraint("cons-bogus", 0, new[] { "1" });

        Assert.Equal(new C1Row("5", "休", "1"), vm._state!.Cons1[0]);
        Assert.Equal(0, vm.UndoStackCount);
    }

    [Fact]
    public void AddAndRemoveCons41sAndCons42sRoundTrip()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };

        vm.AddCons41s("SkillA", "A", "1", "2");
        vm.AddCons42s("SkillA", "SkillB", "X", "Y");
        Assert.Single(vm._state!.Cons41s);
        Assert.Single(vm._state!.Cons42s);

        vm.RemoveConstraint("cons41s", 0);
        vm.RemoveConstraint("cons42s", 0);
        Assert.Empty(vm._state!.Cons41s);
        Assert.Empty(vm._state!.Cons42s);
    }

    [Fact]
    public void MutateConstraintsIsBlockedWhileAJobIsInFlightAndLogsAWarning()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() };
        vm.BeginBoardJob("勤務表をつくる");

        vm.AddCons1("5", "休", "2");

        Assert.Empty(vm._state!.Cons1);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("W", vm.Ui.OpLog[0]); // the block-warning is the most recent log line
    }

    // ===================================================================
    // 実行中ガード・構造編集の土台
    // ===================================================================

    [Fact]
    public void EditBlockedNowIsFalseWhenIdle()
    {
        var vm = new MagiViewModel();
        Assert.False(vm.EditBlockedNow());
        Assert.Null(vm.Ui.Message);
    }

    [Fact]
    public void EditBlockedNowIsTrueAndSetsAnErrorMessageWhenAJobIsInFlight()
    {
        var vm = new MagiViewModel();
        vm.BeginBoardJob("勤務表をつくる");

        Assert.True(vm.EditBlockedNow());
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("勤務表をつくる", vm.Ui.Message);
    }

    [Fact]
    public void Ws1ReturnsNullWithoutLoadedState()
    {
        var vm = new MagiViewModel();
        Assert.Null(vm.Ws1());
    }

    [Fact]
    public void Ws1DerivesDaysFromTheLoadedScheduleWhenPresent()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = new[] { new[] { 0, 0, 0 }, new[] { 0, 0, 0 } } };
        Assert.Equal(3, vm.Ws1()!.Days);
    }

    [Fact]
    public void Ws1FallsBackToStateDayCountWithoutALoadedSchedule()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build() }; // 7-day default state, no _currentSchedule
        Assert.Equal(7, vm.Ws1()!.Days);
    }

    // ===================================================================
    // 目標の検算 (AptBalances)
    // ===================================================================

    [Fact]
    public void AptBalancesReturnsEmptyWithoutLoadedState()
    {
        var vm = new MagiViewModel();
        Assert.Empty(vm.AptBalances());
    }

    [Fact]
    public void AptBalancesDelegatesToV6SanityPortForALoadedState()
    {
        var shifts = new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("A", "A", "2", "") };
        var st = MinimalState.Build(
            shifts: shifts,
            groupShiftApt: new List<IReadOnlyList<string>> { new List<string> { "", "3" } });
        var vm = new MagiViewModel { _state = st };

        var result = vm.AptBalances();

        var expected = V6SanityPort.AptBalances(st);
        Assert.NotEmpty(result); // sanity: this fixture actually produces a row (shift A has demand)
        Assert.Equal(
            expected.Select(b => (b.ShiftIdx, b.Kigou, b.AptSum, b.Capacity, b.IsRest)),
            result.Select(b => (b.ShiftIdx, b.Kigou, b.AptSum, b.Capacity, b.IsRest)));
    }

    // ===================================================================
    // 壁になっている禁止の並びを緩める (RelaxForbiddenRule)
    // ===================================================================

    [Fact]
    public async Task RelaxForbiddenRuleRemovesAllRowsMatchingTheTruncatedKeyOnly()
    {
        var st = MinimalState.Build(cons3n: new List<C3Row>
        {
            new(new List<string> { "休", "A", "", "", "" }),  // truncated key "休→A"
            new(new List<string> { "休", "A", "B", "", "" }), // truncated key "休→A→B" — different, must survive
            new(new List<string> { "休", "A" }),               // no blank at all -> key is also "休→A" (same effective rule)
        });
        // _currentSchedule も要る — 無いと ApplyStructureWithMessage の早期returnパス（LastApplyStructure
        // WithMessageTask=null のまま同期完了）に落ちてしまう（このピースのクラスKDoc・schedule非要求と
        // 誤解しやすい箇所。ApplyWishes等と違いこちらは盤面編集ではなく構造編集なので schedule 任意）。
        var vm = new MagiViewModel { _state = st, _currentSchedule = MinimalState.BuildSchedule() };

        vm.RelaxForbiddenRule("休→A");
        Assert.NotNull(vm.LastApplyStructureWithMessageTask);
        await vm.LastApplyStructureWithMessageTask!;

        var remaining = Assert.Single(vm._state!.Cons3n);
        // RelaxForbiddenRule は行を削除するだけで Pattern の中身自体は変更しない（末尾空白はそのまま）。
        Assert.Equal(new[] { "休", "A", "B", "", "" }, remaining.Pattern);
        Assert.False(vm.Ui.MessageIsError);
        Assert.Contains("2件", vm.Ui.Message);
        Assert.Contains("｜必須違反 ", vm.Ui.Message); // ApplyStructureWithMessage's async completion suffix ran
    }

    [Fact]
    public void RelaxForbiddenRuleReportsNotFoundWhenNoRowMatches()
    {
        var st = MinimalState.Build(cons3n: new List<C3Row> { new(new List<string> { "休", "A" }) });
        var vm = new MagiViewModel { _state = st };

        vm.RelaxForbiddenRule("A→B→C");

        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("見つかりませんでした", vm.Ui.Message);
        Assert.Single(vm._state!.Cons3n); // unchanged
    }

    [Fact]
    public void RelaxForbiddenRuleIsBlockedWhileAJobIsInFlight()
    {
        var st = MinimalState.Build(cons3n: new List<C3Row> { new(new List<string> { "休", "A" }) });
        var vm = new MagiViewModel { _state = st };
        vm.BeginBoardJob("勤務表をつくる");

        vm.RelaxForbiddenRule("休→A");

        Assert.Single(vm._state!.Cons3n); // unchanged
        Assert.True(vm.Ui.MessageIsError);
    }

    // ===================================================================
    // Fixtures
    // ===================================================================

    /// <summary>
    /// 休(0)/A(1)/B(2)の3シフト・G0(canDo 休,A のみ)/G1(canDo 全部)の2グループ・
    /// 職員A(G0)/職員B(G1)の2職員。<see cref="ShortageFixCandidates"/>系のcanDo/wishLocked検証に使う。
    /// </summary>
    private static MagiState ThreeShiftTwoGroupState(
        IReadOnlyDictionary<string, int>? wishes = null,
        IReadOnlyList<C3Row>? cons3n = null)
    {
        var shifts = new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("A", "A", "", ""), new("B", "B", "", "") };
        var groups = new List<Group> { new("G0", "G0"), new("G1", "G1") };
        var groupShift = new List<IReadOnlyList<int>>
        {
            new List<int> { 1, 1, 0 }, // G0: 休,A only
            new List<int> { 1, 1, 1 }, // G1: all
        };
        var staff = new List<Staff> { new("職員A", 0), new("職員B", 1) };
        return MinimalState.Build(
            shifts: shifts, groups: groups, groupShift: groupShift, staffList: staff,
            schedule: ThreeShiftSchedule().ToIntArray2DRows(),
            wishes: wishes, cons3n: cons3n);
    }

    private static int[][] ThreeShiftSchedule() => new[]
    {
        new[] { 0, 0, 0, 0, 0, 0, 0 },
        new[] { 0, 0, 0, 0, 0, 0, 0 },
    };

    // ===================================================================
    // 画面層の精読 #2（Android 3.6xx）の C# 移植分
    // ===================================================================

    private static int[][] AltBoard(int i, int j, int k)
    {
        var b = MinimalState.BuildSchedule();
        b[i][j] = k;
        return b;
    }

    /// <summary>案 1 の診断を待っている間に案 2 を当てたら、案 1 の結果は画面へ書かない（書くと、画面は案 1・中の勤務表は案 2 になる）。</summary>
    [Fact]
    public async Task ApplyingAnotherAlternativeDropsTheEarlierCheck()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        await vm.CaptureAlternatives(new[] { AltBoard(0, 0, 1), AltBoard(1, 1, 1) });
        var ui = new QueuedSyncContext();
        ui.Run(() => vm.ApplyAlternative(0));
        ui.Run(ui.RunNextPosted);   // 違反の数え直しは終わり、診断を待っている
        var first = vm.LastApplyAlternativeTask!;
        ui.WaitForPosted();
        ui.Run(() => vm.ApplyAlternative(1));
        ui.RunUntil(first);
        Assert.True(first.IsCanceled);
        ui.RunUntil(vm.LastApplyAlternativeTask!);
        Assert.StartsWith("他の案 2 を適用しました", vm.Ui.Message);
        Assert.Equal(1, vm.Ui.Schedule[1][1]);
        Assert.Equal(0, vm.Ui.Schedule[0][0]);
    }

    /// <summary>[Android dashboard-3] 案は盤面まるごと＝適用後も残りの案へ切り替えられる。適用中の案を覚え、
    /// 元に戻す/やり直すで盤面と一緒に一覧も戻す。</summary>
    [Fact]
    public async Task ApplyingAnAlternativeKeepsTheListAndUndoRestoresBoardAndList()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        await vm.CaptureAlternatives(new[] { AltBoard(0, 0, 1), AltBoard(1, 1, 1) });
        Assert.Equal(-1, vm.Ui.AlternativeApplied);

        vm.ApplyAlternative(0);
        await vm.LastApplyAlternativeTask!;
        Assert.Equal(2, vm.Ui.Alternatives.Count);
        Assert.Equal(0, vm.Ui.AlternativeApplied);

        vm.ApplyAlternative(1);   // 残りの案へそのまま切り替えられる
        await vm.LastApplyAlternativeTask!;
        Assert.Equal(1, vm._currentSchedule![1][1]);
        Assert.Equal(0, vm._currentSchedule![0][0]);
        Assert.Equal(1, vm.Ui.AlternativeApplied);

        vm.Undo();
        Assert.Equal(1, vm._currentSchedule![0][0]);   // 案1の盤面
        Assert.Equal(2, vm.Ui.Alternatives.Count);
        Assert.Equal(0, vm.Ui.AlternativeApplied);
        vm.Undo();
        Assert.Equal(0, vm._currentSchedule![0][0]);   // 案を適用する前の盤面
        Assert.Equal(-1, vm.Ui.AlternativeApplied);
        Assert.Equal(2, vm.Ui.Alternatives.Count);
        vm.Redo();
        Assert.Equal(1, vm._currentSchedule![0][0]);
        Assert.Equal(0, vm.Ui.AlternativeApplied);

        vm.SetCell(1, 3, 1);   // 手編集で案は古くなる＝外す（元に戻すと戻る）
        Assert.Empty(vm.Ui.Alternatives);
        vm.Undo();
        Assert.Equal(2, vm.Ui.Alternatives.Count);
    }

    /// <summary>[Android 3.529.0] 案を計算した後に盤面/設定が変わっていれば、その案は適用しない。</summary>
    [Fact]
    public async Task ApplyAlternativeRejectsWhenTheBoardChangedSinceTheAlternativesWereComputed()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        await vm.CaptureAlternatives(new[] { AltBoard(0, 0, 1) });
        vm._currentSchedule![1][3] = 1;   // PushUndo を通らない書き換え（防御の確認）

        vm.ApplyAlternative(0);

        Assert.Null(vm.LastApplyAlternativeTask);
        Assert.Equal(0, vm._currentSchedule![0][0]);
        Assert.Empty(vm.Ui.Alternatives);
        Assert.True(vm.Ui.MessageIsError);
    }

    /// <summary>[Android editors-5] 表示色は表示だけの変更＝変えても戻しても、他の案・作成の印・完了の要約を消さず検査も回さない。
    /// 同じ色への続けての変更は1つの「元に戻す」、違う色は別の段。</summary>
    [Fact]
    public async Task ColourChangesKeepAlternativesAndShareOneUndoEntryPerColour()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        await vm.CaptureAlternatives(new[] { AltBoard(0, 0, 1) });
        vm.Ui.EngineRan = true;
        vm.Ui.RunDelta = "人員不足 2 → 1";

        vm.SetShiftColor("休", "#111111");
        vm.SetShiftColor("休", "#222222");
        Assert.Equal(1, vm.UndoStackCount);
        vm.SetViolationColor("#333333");
        Assert.Equal(2, vm.UndoStackCount);
        Assert.Equal("#222222", vm.Ui.ShiftColorHex[0]);
        Assert.Equal("#333333", vm.Ui.ViolationColorHex);

        vm.SetShiftColor("休", "#222222");   // 同じ色＝何もしない
        Assert.Equal(2, vm.UndoStackCount);

        vm.Undo();
        Assert.False(vm._state!.ShiftColors.ContainsKey("__vio__"));
        Assert.Equal("#222222", vm.Ui.ShiftColorHex[0]);
        vm.Undo();
        Assert.False(vm._state!.ShiftColors.ContainsKey("休"));
        vm.Redo();
        Assert.Equal("#222222", vm.Ui.ShiftColorHex[0]);
        vm.Undo();
        Assert.Single(vm.Ui.Alternatives);
        Assert.True(vm.Ui.EngineRan);
        Assert.Equal("人員不足 2 → 1", vm.Ui.RunDelta);
        Assert.Null(vm.LastRefreshCheckTask);

        vm.SetCell(1, 3, 1);   // 盤面の編集のあとは新しい段になる
        vm.SetShiftColor("休", "#444444");
        Assert.Equal(2, vm.UndoStackCount);
    }

    /// <summary>[Android schedule-6] 全員への一括の希望は、そのシフトを担当できる職員だけに付ける
    /// （担当外の希望は実現も表示もされず、その人の既存の希望を黙って消すだけだった）。</summary>
    [Fact]
    public void SetWishesForDaysForAllStaffSkipsStaffWhoCannotWorkTheShift()
    {
        var st = MinimalState.Build(
            groups: new List<Group> { new("G0", "G0"), new("G1", "G1") },
            staffList: new List<Staff> { new("職員1", 0), new("職員2", 1) },
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1 }, new List<int> { 1, 0 } },
            groupShiftApt: new List<IReadOnlyList<string>> { new List<string> { "", "" }, new List<string> { "", "" } },
            wishes: new Dictionary<string, int> { ["1,2"] = 0 });
        var vm = new MagiViewModel { _state = st };

        vm.SetWishesForDays(null, new[] { 2 }, 1);

        Assert.Equal(1, vm._state!.Wishes["0,2"]);
        Assert.Equal(0, vm._state!.Wishes["1,2"]);   // 担当外の職員の既存の希望は残る
        Assert.Contains("担当外1名を除く", vm.Ui.OpLog[0]);
    }

    /// <summary>[Android schedule-11] 同じメモは二重に積まない。</summary>
    [Fact]
    public void AddReviewMemoRefusesADuplicate()
    {
        var vm = new MagiViewModel();
        vm.AddReviewMemo("夜勤明けの休を見直す");
        vm.AddReviewMemo(" 夜勤明けの休を見直す ");
        Assert.Single(vm.Ui.ReviewMemos);
        Assert.Equal("すでに見直し候補にあります（条件タブ＞年間マスター）", vm.Ui.Message);
    }

    /// <summary>[Android editors 取りこぼし] 全員が個人設定済みなら何も書かない（適切回数の書き換えも undo もしない）で知らせる。</summary>
    [Fact]
    public void SetGroupRangeWritesNothingWhenEveryMemberAlreadyHasAPersonalRange()
    {
        var st = MinimalState.Build(
            staffRange: new Dictionary<string, Range> { ["0,1"] = new("1", "1"), ["1,1"] = new("2", "2") },
            groupShiftApt: new List<IReadOnlyList<string>> { new List<string> { "", "3" } });
        var vm = new MagiViewModel { _state = st, _currentSchedule = MinimalState.BuildSchedule() };

        vm.SetGroupRange(0, 1, "2", "4");

        Assert.Same(st, vm._state);
        Assert.Equal("3", vm._state!.GroupShiftApt[0][1]);
        Assert.Equal(0, vm.UndoStackCount);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("全員が個人設定済み", vm.Ui.Message);
    }

    /// <summary>[Android dashboard-15] 回数固定の緩和は「N回に固定」の行だけ＝再検査で行が消える前の2回目のタップで幅を更に広げない。</summary>
    [Fact]
    public void RelaxStaffRangePinDoesNotWidenTwiceOnADoubleTap()
    {
        var st = MinimalState.Build(staffRange: new Dictionary<string, Range> { ["0,1"] = new("2", "2") });
        var vm = new MagiViewModel { _state = st };

        vm.RelaxStaffRangePin(0, 1, 0, 1);
        vm.RelaxStaffRangePin(0, 1, 0, 1);

        Assert.Equal(new Range("2", "3"), vm._state!.StaffRange["0,1"]);
    }

    /// <summary>[Android editors-16] 入力ガイドの「ルール N件」は全族の行数の和（スキルグループの2族・希望の前日に禁止も数える）。</summary>
    [Fact]
    public void GetSetupCountsIncludesSkillGroupRulesAndCons3w()
    {
        var st = MinimalState.Build(
            cons41s: new List<C41Row> { new("L", "A", "1", "") },
            cons42s: new List<C42Row> { new("L", "L", "A", "A") }) with { Cons3w = new List<C3wRow> { new("A", "休") } };
        var vm = new MagiViewModel { _state = st };
        Assert.Equal(3, vm.GetSetupCounts().Constraints);
    }

    [Fact]
    public void NeedUpperLabelCarriesTheSecondPatternCaveatWhenItIsOff()
    {
        Assert.Equal("上限人数", MagiViewModel.NeedUpperLabel(use2: true));
        Assert.Equal("上限人数", MagiViewModel.NeedUpperLabel(use2: false));
        Assert.Equal("上限", MagiViewModel.NeedUpperLabel(use2: false, shortLabel: true));
    }

    [Fact]
    public async Task UndoAndRedoRestoreWishDisplayImmediatelyFromTheSameSnapshot()
    {
        var st = ThreeShiftTwoGroupState(wishes: new Dictionary<string, int> { ["0,0"] = 1 });
        var vm = new MagiViewModel { _state = st, _currentSchedule = MinimalState.BuildSchedule() };
        vm.SetWish(0, 0, 0);
        if (vm.LastRefreshCheckTask is { } t) await t;
        Assert.Equal(0, vm.Ui.Wishes["0,0"]);
        vm.Undo();   // 検査の完了を待たずに、元に戻すだけで表示が戻る
        Assert.Equal(1, vm.Ui.Wishes["0,0"]);
        Assert.Equal(vm._currentSchedule!.Select(r => r.ToList()), vm.Ui.Schedule.Select(r => r.ToList()));
        // Undo の背景検査が Redo の後に古い表示を書き戻す競合を避ける。
        if (vm.LastRefreshCheckTask is { } tu) await tu;
        vm.Redo();
        Assert.Equal(0, vm.Ui.Wishes["0,0"]);
    }

    [Fact]
    public void CellNoticeUndoesOnlyItsOwnOperation()
    {
        var vm = new MagiViewModel { _state = ThreeShiftTwoGroupState(wishes: new Dictionary<string, int>()), _currentSchedule = MinimalState.BuildSchedule() };
        var before = vm._currentSchedule![0][0];
        var other = before == 1 ? 2 : 1;
        vm.SetCell(0, 0, other);
        var first = vm.Ui.OpNotice!;
        vm.SetCell(0, 1, vm._currentSchedule![0][1] == 1 ? 2 : 1);
        vm.UndoNotice(first);   // 後に別の操作がある＝戻さない
        Assert.Equal(other, vm._currentSchedule![0][0]);
        Assert.True(vm.Ui.MessageIsError);   // 戻せなかった＝失敗の色で理由を出す
        Assert.Contains("通知からは戻せません", vm.Ui.Message);
        var second = vm.Ui.OpNotice!;
        vm.UndoNotice(second);   // 自分の操作は戻る（1 日目の変更は残る）
        Assert.Equal(other, vm._currentSchedule![0][0]);
        Assert.NotEqual(second.Id, first.Id);
    }

    // ===================================================================
    // EqualizeGroupCounts（C# のみ＝Kotlin の画面モデルにはホストのテストが無い）
    // ===================================================================

    /// <summary>1 人目が全日 A・2 人目が全日 休（<paramref name="group1"/> と <paramref name="group2"/> の人）。1 日目のほかは希望で固定＝入れ替えられるのは 1 日だけで、ずれは残る。</summary>
    private static MagiViewModel EqualizeVm(int group1, int group2)
    {
        var sched = new[] { Enumerable.Repeat(1, 14).ToArray(), Enumerable.Repeat(0, 14).ToArray() };
        var st = MinimalState.Build(startDate: "2026-12-01", endDate: "2026-12-14",
            groups: new List<Group> { new("G0", "G0"), new("G1", "G1") },
            staffList: new List<Staff> { new("職員A", group1), new("職員B", group2) }, schedule: sched.ToIntArray2DRows(),
            wishes: Enumerable.Range(1, 13).SelectMany(j => new[] { ($"0,{j}", 1), ($"1,{j}", 0) }).ToDictionary(x => x.Item1, x => x.Item2));
        var vm = new MagiViewModel { _state = st, _currentSchedule = sched };
        vm.Ui.EngineRan = true;
        return vm;
    }

    /// <summary>[Android 3.727.165] 計算の開始を知らせ、計算中にもう一度押したら知らせて重ねない。そろえたら「自動作成済み」は下りる。</summary>
    [Fact]
    public async Task EqualizeGroupCountsTellsTheStartAndTheSecondPress()
    {
        var vm = EqualizeVm(0, 0);

        var first = vm.EqualizeGroupCounts();
        Assert.Equal("グループ内の回数をそろえています…", vm.Ui.OpNotice!.Text);
        Assert.False(vm.Ui.OpNotice!.Undoable);
        await vm.EqualizeGroupCounts();
        Assert.Equal("グループ内の回数をそろえている途中です。終わるまでお待ちください", vm.Ui.OpNotice!.Text);
        Assert.False(vm.Ui.OpNotice!.Undoable);
        await first;

        Assert.Equal("グループ内の回数をそろえました: 入れ替え 1件", vm.Ui.OpNotice!.Text);
        Assert.True(vm.Ui.OpNotice!.Undoable);
        Assert.Equal(1, vm.UndoStackCount);
        Assert.False(vm.Ui.EngineRan);
        Assert.True(vm.Ui.RanBeforeEdit);
    }

    /// <summary>[Android 3.727.165] 比べるグループが無いときは、変化なしと別の文で言う。段も「自動作成済み」も動かさない。</summary>
    [Fact]
    public async Task EqualizeGroupCountsSaysThereIsNoGroupToCompare()
    {
        var vm = EqualizeVm(0, 1);

        await vm.EqualizeGroupCounts();

        Assert.Equal("選んだシフトには、回数をそろえるグループ（2人以上が担当）がありません", vm.Ui.OpNotice!.Text);
        Assert.False(vm.Ui.OpNotice!.Undoable);
        Assert.Equal(0, vm.UndoStackCount);
        Assert.True(vm.Ui.EngineRan);
    }

    /// <summary>「元に戻す」の無い結果の通知（相談の済など）は、段を積まない＝先頭は前の操作の段。押されても前の操作を戻さない。</summary>
    [Fact]
    public void ANoticeWithoutUndoNeverUndoesAnEarlierOperation()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.SetCell(0, 0, 1);
        vm.AddConsult(new ConsultItem("x", "y"));
        vm.RemoveConsult(vm.Ui.Consults[0]);
        var done = vm.Ui.OpNotice!;
        Assert.False(done.Undoable);

        vm.UndoNotice(done);

        Assert.Equal(1, vm._currentSchedule![0][0]);
        Assert.Equal(1, vm.UndoStackCount);
    }
}

file static class TestFixtureExtensions
{
    /// <summary>int[][] -> IReadOnlyList&lt;IReadOnlyList&lt;int&gt;&gt; for MinimalState.Build's schedule param.</summary>
    public static IReadOnlyList<IReadOnlyList<int>> ToIntArray2DRows(this int[][] a) =>
        a.Select(row => (IReadOnlyList<int>)row.ToList()).ToList();

}
