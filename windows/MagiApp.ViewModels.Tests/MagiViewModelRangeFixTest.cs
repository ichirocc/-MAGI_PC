using MagiApp.ViewModels.Tests.TestSupport;
using MagiApp.ViewModels.Work;
using MagiEngine.Model;
using MagiEngine.V6;
using Range = MagiEngine.Model.Range;

namespace MagiApp.ViewModels.Tests;

/// <summary>「上限超過・下限割れを減らすと」の文（Kotlin <c>RangeFixTrialTest.words…</c>）と、試算の進み方・適用・取り消し（C# だけ）。</summary>
[Collection("OptimizationRepositoryState")]
public class MagiViewModelRangeFixTest
{
    public MagiViewModelRangeFixTest() { OptimizationRepository.SetRunning(false); OptimizationRepository.Clear(); }

    [Fact]
    public void WordsSayTheCountTheCostAndWhatWasNotFound()
    {
        var staff = new[] { "職員1", "職員2", "職員3" };
        var shifts = new[] { "Aﾃ", "休" };
        string Label(string f) => f == "c1" ? "期間の制約" : f;
        RangeFixTrial.Fix Fix(int count, double after, params (string, int)[] diff) => new(Array.Empty<int[]>(), count, 1000.0, after, diff.ToDictionary(x => x.Item1, x => x.Item2), 8);
        var a = new RangeFixTrial.Row(new(2, 1, 13, 10), Fix(12, 1100.0, ("high", -1), ("c1", 2)));
        var b = new RangeFixTrial.Row(new(0, 0, 3, 4), Fix(4, 1020.0, ("low", -1)));
        var hard = new RangeFixTrial.Row(new(1, 0, 5, 4), Fix(4, 1500.0, ("high", -1), ("covU", -1)));
        var none = new RangeFixTrial.Row(new(1, 1, 11, 10), null);
        Assert.Equal("職員3さん 休：13回→12回（上限10回）", RangeFixText.RowHead(a, staff, shifts));
        Assert.Equal("職員1さん Aﾃ：3回→4回（下限4回）", RangeFixText.RowHead(b, staff, shifts));
        Assert.Equal("要調整の重みが約10.0%増える（+100）\n増える：期間の制約 +2\n変わるマス 8", RangeFixText.RowDetail(a.Fix!, Label));
        Assert.StartsWith("必須違反が1件減る\n", RangeFixText.RowDetail(hard.Fix!, Label));
        Assert.Equal("職員3さん 休を12回にしますか？", RangeFixText.ConfirmTitle(a, staff, shifts));
        Assert.EndsWith("「元に戻す」で取り消せます。", RangeFixText.ConfirmText(a.Fix!, Label));
        RangeFixView View(int total, params RangeFixTrial.Row[] rows) => new(rows, total, Running: false, Stale: false, Failed: false);
        Assert.Equal(new[] { hard, b, a }, RangeFixText.Found(View(4, a, none, b, hard)));
        Assert.Equal("減らし方が見つからなかった所：職員2さん 休", RangeFixText.Summary(View(2, a, none), staff, shifts));
        Assert.Equal("途中で止めました（3か所のうち 1か所を試しました）。", RangeFixText.Summary(View(3, a), staff, shifts));
        Assert.Null(RangeFixText.Summary(View(1, a), staff, shifts));
        Assert.NotNull(RangeFixText.Summary(View(2), staff, shifts));
        Assert.Contains("12か所", RangeFixText.Intro(12));
        Assert.Contains("約120秒", RangeFixText.Intro(12));
    }

    /// <summary>職員 0 は 7 日とも勤務で、その上限は 5 回。</summary>
    private static MagiViewModel NewVm(RangeFixTrial.Solver solver)
    {
        var st = MinimalState.Build();
        var rest = Rest;
        var board = new[] { Enumerable.Repeat(1 - rest, 7).ToArray(), Enumerable.Repeat(rest, 7).ToArray() };
        st = st with { StaffRange = new Dictionary<string, Range> { [$"0,{1 - rest}"] = new Range("", "5") }, Schedule = board };
        return new MagiViewModel { _state = st, _currentSchedule = board, _hydrated = true, RangeFixSolverForTest = _ => solver };
    }

    private static RangeFixTrial.Solver RestFirstDay(int rest) => (_, b, s) =>
    {
        var c = b.Copy2D();
        c[s.Staff][0] = rest;
        return new RangeFixTrial.Solved(c);
    };

    private static int Rest => ScheduleUtil.RestShiftIndex(MinimalState.Build())!.Value;

    [Fact]
    public async Task ApplyReplacesTheBoardAndUndoRestoresIt()
    {
        var vm = NewVm(RestFirstDay(Rest));
        Assert.Equal(2, Assert.Single(vm.RangeFixSpots()).Out);
        var board = vm._currentSchedule!.Copy2D();
        vm.StartRangeFixTrial();
        await vm.LastRangeFixTask!;
        var row = Assert.Single(vm.RangeFixViewNow()!.Rows);
        Assert.Equal(6, row.Fix!.Count);
        Assert.Equal(board, vm._currentSchedule);
        Assert.Equal(0, vm.UndoStackCount);
        vm.ApplyRangeFix(row);
        await vm.LastApplyAlternativeTask!;
        Assert.Equal(row.Fix.Board, vm._currentSchedule);
        Assert.Equal(1, Assert.Single(vm.RangeFixSpots()).Out);
        Assert.StartsWith("回数を直した表（", vm.Ui.Message);
        vm.Undo();
        Assert.Equal(board, vm._currentSchedule);
    }

    [Fact]
    public async Task ResultOfAnOlderBoardIsNotApplied()
    {
        var vm = NewVm(RestFirstDay(Rest));
        vm.StartRangeFixTrial();
        await vm.LastRangeFixTask!;
        var row = vm.RangeFixViewNow()!.Rows[0];
        var moved = vm._currentSchedule!.Copy2D();
        moved[0][3] = Rest;
        vm._currentSchedule = moved;
        Assert.True(vm.RangeFixViewNow()!.Stale);
        vm.ApplyRangeFix(row);
        Assert.Same(moved, vm._currentSchedule);
        Assert.True(vm.Ui.MessageIsError);
    }

    [Fact]
    public async Task MissingSolverFailsAndNoLimitsMeansNoSpots()
    {
        var vm = NewVm((_, _, _) => null);
        vm.StartRangeFixTrial();
        await vm.LastRangeFixTask!;
        Assert.True(vm.RangeFixViewNow()!.Failed);
        Assert.False(vm.Ui.RangeFixBusy);
        vm._state = vm._state! with { StaffRange = new Dictionary<string, Range>() };
        Assert.Empty(vm.RangeFixSpots());
    }
}
