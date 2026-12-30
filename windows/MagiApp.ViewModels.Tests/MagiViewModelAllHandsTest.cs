using MagiApp.ViewModels.Tests.TestSupport;
using MagiApp.ViewModels.Work;
using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels.Tests;

/// <summary>「全員がそろう日を増やすと」の文（Kotlin <c>AllHandsTrialTest.words…</c>）と、試算の進み方・適用・取り消し（C# だけ）。</summary>
[Collection("OptimizationRepositoryState")]
public class MagiViewModelAllHandsTest
{
    public MagiViewModelAllHandsTest() { OptimizationRepository.SetRunning(false); OptimizationRepository.Clear(); }

    private static string Label(string f) => f switch { "c1" => "期間の制約", "low" => "下限割れ", _ => f };

    [Fact]
    public void WordsSayTheDaysTheCostAndWhatIsLeft()
    {
        const string s = "2026-09-01";
        var groups = new[] { "グループ0" };
        var none2D = Array.Empty<int[]>();
        var g = new AllHandsTrial.Gap(0, 0, 0, 0, 5, 2);
        var f = new AllHandsTrial.Fix(none2D, new[] { 3, 4 }, 0, 68_250.0, 69_986.0, new Dictionary<string, int> { ["c1"] = 7, ["low"] = 2, ["fair"] = 2, ["weekly"] = -4, ["allHands"] = -2 }, 25);
        var r = new AllHandsTrial.Row(g, f);
        Assert.Equal("9/1〜9/6：9/4(金)・9/5(土) にそろう", AllHandsText.RowHead(r, s, groups, named: false));
        var oneDay = new AllHandsTrial.Row(g with { From = 4, To = 4, Short = 1 }, new AllHandsTrial.Fix(none2D, new[] { 4 }, 0, 1.0, 1.0, new Dictionary<string, int>(), 1));
        Assert.Equal("グループ0 9/5(土) にそろう", AllHandsText.RowHead(oneDay, s, groups, named: true));
        ObjectiveWeights.Method = ObjectiveMethod.Weights;
        Assert.Equal("要調整の重みが約2.5%増える（+1,736）\n増える：期間の制約 +7、下限割れ +2 ほか\n変わるマス 25", AllHandsText.RowDetail(f, Label));
        var partial = new AllHandsTrial.Fix(none2D, new[] { 3 }, 1, 100.0, 90.0, new Dictionary<string, int> { ["allHands"] = 0 }, 3);
        Assert.Equal("要調整の重みが約10.0%減る（−10）\nほかの期間で、そろう日が減ります\nこの期間は、まだ 1日足りません\n変わるマス 3", AllHandsText.RowDetail(partial, Label));
        Assert.StartsWith("グループ0 がそろわない期間が 2つあります。", AllHandsText.Intro(new[] { g, g with { Win = 1 } }, groups));
        var none = new AllHandsTrial.Row(g with { Win = 1, From = 6, To = 12 }, null);
        AllHandsView View(int total, params AllHandsTrial.Row[] rows) => new(rows, total, Running: false, Stale: false, Failed: false);
        Assert.Equal("そろえ方が見つからなかった期間：9/7〜9/13", AllHandsText.Summary(View(2, r, none), s));
        Assert.Null(AllHandsText.Summary(View(1, r), s));
        Assert.False(string.IsNullOrEmpty(AllHandsText.Summary(View(2), s)));
    }

    /// <summary>s0 は毎日勤務、s1 は毎日休。1 か月に 1 日、全員が休以外に就く日が要る。</summary>
    private static (MagiViewModel Vm, int Work) NewVm()
    {
        var st = MinimalState.Build();
        var rest = ScheduleUtil.RestShiftIndex(st)!.Value;
        var work = 1 - rest;
        var board = new[] { Enumerable.Repeat(work, 7).ToArray(), Enumerable.Repeat(rest, 7).ToArray() };
        st = st with { ConsAllHands = new[] { new AllHandsRow(st.Groups[0].Kigou, new[] { st.Shifts[rest].Kigou }, "1-7", "1") }, Schedule = board };
        return (new MagiViewModel { _state = st, _currentSchedule = board, _hydrated = true }, work);
    }

    private static AllHandsTrial.Solver FillFirstDay(int work) => (_, b, g) =>
    {
        var c = b.Copy2D();
        foreach (var row in c) row[g.From] = work;
        return new AllHandsTrial.Solved(c);
    };

    [Fact]
    public async Task ApplyReplacesTheBoardAndUndoRestoresIt()
    {
        var (vm, work) = NewVm();
        Assert.Single(vm.AllHandsGapsWith(FillFirstDay(work)));
        var board = vm._currentSchedule!.Copy2D();
        vm.StartAllHandsTrial();
        await vm.LastAllHandsTask!;
        var row = Assert.Single(vm.AllHandsViewNow()!.Rows);
        Assert.NotNull(row.Fix);
        Assert.Equal(board, vm._currentSchedule);
        Assert.Equal(0, vm.UndoStackCount);
        vm.ApplyAllHands(row);
        await vm.LastApplyAlternativeTask!;
        Assert.Equal(row.Fix!.Board, vm._currentSchedule);
        Assert.Empty(vm.AllHandsGaps());
        Assert.StartsWith("全員がそろう日（", vm.Ui.Message);
        vm.Undo();
        Assert.Equal(board, vm._currentSchedule);
    }

    [Fact]
    public async Task ResultOfAnOlderBoardIsNotApplied()
    {
        var (vm, work) = NewVm();
        vm.AllHandsGapsWith(FillFirstDay(work));
        vm.StartAllHandsTrial();
        await vm.LastAllHandsTask!;
        var row = vm.AllHandsViewNow()!.Rows[0];
        var moved = vm._currentSchedule!.Copy2D();
        moved[0][3] = 1 - work;
        vm._currentSchedule = moved;
        Assert.True(vm.AllHandsViewNow()!.Stale);
        vm.ApplyAllHands(row);
        Assert.Same(moved, vm._currentSchedule);
        Assert.True(vm.Ui.MessageIsError);
    }

    [Fact]
    public async Task MissingSolverFailsAndNoRuleMeansNoGaps()
    {
        var (vm, _) = NewVm();
        vm.AllHandsGapsWith((_, _, _) => null);
        vm.StartAllHandsTrial();
        await vm.LastAllHandsTask!;
        Assert.True(vm.AllHandsViewNow()!.Failed);
        Assert.False(vm.Ui.AllHandsBusy);
        vm._state = vm._state! with { ConsAllHands = Array.Empty<AllHandsRow>() };
        Assert.Empty(vm.AllHandsGaps());
    }
}

file static class AllHandsTestExtensions
{
    public static IReadOnlyList<AllHandsTrial.Gap> AllHandsGapsWith(this MagiViewModel vm, AllHandsTrial.Solver solver)
    {
        vm.AllHandsSolverForTest = _ => solver;
        return vm.AllHandsGaps();
    }
}
