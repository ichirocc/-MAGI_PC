using MagiApp.ViewModels.Tests.TestSupport;
using MagiApp.ViewModels.Work;
using MagiEngine.V6;

namespace MagiApp.ViewModels.Tests;

/// <summary>「休の上限を増やすと良くなる日」の文（Kotlin <c>RestCapTrialTest.texts</c>）と、試算の進み方（C# だけ）。</summary>
[Collection("OptimizationRepositoryState")]
public class MagiViewModelRestCapTest
{

    public MagiViewModelRestCapTest() { OptimizationRepository.SetRunning(false); OptimizationRepository.Clear(); }

    private static RestCapTrial.Row Row(int day, double drop, int before = 1, int after = 2, int hardControl = 0) => new(day, before, after, hardControl, 0, drop);

    [Fact]
    public void Texts()
    {
        const string s = "2026-01-01";
        Assert.Equal("休の上限が 0 人の日が 7日あります。1日ずつ上限を 1 人にして組み直し、良くなるかを調べます（約80秒）。", RestCapText.Intro(7));
        Assert.Equal("1/2(金)：要調整の重みが約36%減る", RestCapText.RowHead(Row(1, 0.36), s));
        Assert.Equal("1/2(金)：必須違反が減る", RestCapText.RowHead(Row(1, 0.36, hardControl: 1), s));
        Assert.Equal("この日に休む人 2人→4人（上限 1 人を超えます）", RestCapText.RowPeople(Row(1, 0.36, 2, 4)));
        Assert.Equal("この日に休む人 0人→1人", RestCapText.RowPeople(Row(1, 0.36, 0, 1)));
        RestCapTrial.Row good = Row(1, 0.3), flat = Row(2, 0.01);
        RestCapView View(int total, params RestCapTrial.Row[] r) => new(r, total, Running: false, Stale: false, Failed: false);
        Assert.Null(RestCapText.Summary(View(2, good) with { Running = true }, s));
        Assert.Null(RestCapText.Summary(View(1, good), s));
        Assert.Equal("はっきりとは良くならなかった日：1/3", RestCapText.Summary(View(2, good, flat), s));
        Assert.Equal("どの日も、上限を増やしてもはっきりとは良くなりませんでした。", RestCapText.Summary(View(1, flat), s));
        Assert.Equal("途中で止めました（3日のうち 1日を試しました）。", RestCapText.Summary(View(3, good), s));
        Assert.Equal(RestCapText.UnsettledText, RestCapText.Summary(View(3) with { Unsettled = true }, s));
        Assert.Null(RestCapText.Summary(View(3) with { Failed = true }, s));
        Assert.Equal("止めました。まだどの日も試していません。", RestCapText.Summary(View(3), s));
    }

    private static MagiViewModel NewVm()
    {
        var st = MinimalState.Build(wishes: new Dictionary<string, int> { ["0,2"] = 1 });
        st = st with { Use2Patterns = true, NeedDay2 = new Dictionary<string, string> { ["0,1"] = "0", ["0,4"] = "0" } };
        return new MagiViewModel { _state = st, _currentSchedule = MinimalState.BuildSchedule(), _hydrated = true };
    }

    /// <summary>対照の回は盤面の採点をそのまま、上限を上げた回は重みを半分にして返す。</summary>
    private static RestCapTrial.Solver Half(MagiViewModel vm, Action? onDay = null)
    {
        var st0 = vm._state;
        return (st, _, b, before) =>
        {
            if (ReferenceEquals(st, st0)) return new RestCapTrial.Solved(b, before);
            onDay?.Invoke();
            return new RestCapTrial.Solved(b, before with { WeightedScore = before.WeightedScore / 2 });
        };
    }

    [Fact]
    public async Task TriesEveryDayAndLeavesStateAndBoardAlone()
    {
        var vm = NewVm();
        vm.RestCapSolverForTest = _ => Half(vm);
        var st = vm._state;
        var board = vm._currentSchedule!.Copy2D();
        vm.StartRestCapTrial();
        await vm.LastRestCapTask!;
        var v = vm.RestCapViewNow()!;
        Assert.Equal(new[] { 1, 4 }, v.Rows.Select(r => r.Day));
        Assert.All(v.Rows, r => Assert.True(r.Helps));
        Assert.False(v.Running || v.Stale || v.Failed || v.Unsettled);
        Assert.False(vm.Ui.RestCapBusy);
        Assert.Same(st, vm._state);
        Assert.Equal(board, vm._currentSchedule);
        Assert.Equal(0, vm.UndoStackCount);
        vm._currentSchedule = new[] { new[] { 1, 0, 0, 0, 0, 0, 0 }, new[] { 0, 0, 0, 0, 0, 0, 0 } };
        Assert.True(vm.RestCapViewNow()!.Stale);
    }

    [Fact]
    public async Task CancelKeepsFinishedDays()
    {
        var vm = NewVm();
        var n = 0;
        using var second = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        vm.RestCapSolverForTest = _ => Half(vm, () => { if (++n == 2) { second.Set(); go.Wait(); } });
        vm.StartRestCapTrial();
        Assert.True(second.Wait(10_000));
        vm.CancelRestCapTrial();
        go.Set();
        await vm.LastRestCapTask!;
        var v = vm.RestCapViewNow()!;
        Assert.Equal((1, 2, false), (v.Done, v.Total, v.Running));
    }

    [Fact]
    public async Task UnsettledBoardSkipsTheDaysAndMissingSolverFails()
    {
        var vm = NewVm();
        vm.RestCapSolverForTest = _ => (_, _, b, before) => new RestCapTrial.Solved(b, before with { WeightedScore = before.WeightedScore / 2 });
        vm.StartRestCapTrial();
        await vm.LastRestCapTask!;
        Assert.True(vm.RestCapViewNow()!.Unsettled);
        Assert.Empty(vm.RestCapViewNow()!.Rows);
        vm.RestCapSolverForTest = _ => (_, _, _, _) => null;
        vm.StartRestCapTrial();
        await vm.LastRestCapTask!;
        Assert.True(vm.RestCapViewNow()!.Failed);
    }
}
