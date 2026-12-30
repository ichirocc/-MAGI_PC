using MagiApp.ViewModels.Tests.TestSupport;
using MagiApp.ViewModels.Work;
using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels.Tests;

/// <summary>「必要人数を減らすと良くなる日」の文（Kotlin <c>NeedTrialTest.texts</c>）と、試算の進み方（C# だけ）。</summary>
[Collection("OptimizationRepositoryState")]
public class MagiViewModelNeedTrialTest
{
    public MagiViewModelNeedTrialTest() { OptimizationRepository.SetRunning(false); OptimizationRepository.Clear(); }

    private static NeedTrial.Row Row(int day, double drop, int hardControl = 0) => new(new NeedTrial.Spot(day, 1), 1, 0, hardControl, 0, drop);

    [Fact]
    public void Texts()
    {
        const string s = "2026-01-01";
        var sy = new[] { "休", "A" };
        Assert.Equal("人手がちょうどの日とシフトから、効きそうな所を最大 8か所選びます。1か所ずつ必要人数を 1 人減らして組み直し、良くなるかを調べます（最大で約90秒）。", NeedTrialText.Intro());
        Assert.Equal("1/2(金) A：要調整の重みが約36%減る", NeedTrialText.RowHead(Row(1, 0.36), s, sy));
        Assert.Equal("1/2(金) A：必須違反が減る", NeedTrialText.RowHead(Row(1, 0.36, hardControl: 1), s, sy));
        Assert.Equal("この日の A 1人→0人", NeedTrialText.RowPeople(Row(1, 0.36), sy));
        NeedTrial.Row good = Row(1, 0.3), flat = Row(2, 0.01);
        NeedTrialView View(int? total, params NeedTrial.Row[] r) => new(r, total, Running: false, Stale: false, Failed: false);
        string? Sum(NeedTrialView v) => NeedTrialText.Summary(v, s, sy);
        Assert.Equal("試す所を選んでいます…", NeedTrialText.Progress(View(null) with { Running = true }));
        Assert.Equal("試しています… 1/3か所", NeedTrialText.Progress(View(3, good) with { Running = true }));
        Assert.Null(Sum(View(2, good) with { Running = true }));
        Assert.Null(Sum(View(1, good)));
        Assert.Equal("はっきりとは良くならなかった所：1/3 A", Sum(View(2, good, flat)));
        Assert.Equal("試した1か所は、1 人減らしてもはっきりとは良くなりませんでした。", Sum(View(1, flat)));
        Assert.Equal("途中で止めました（3か所のうち 1か所を試しました）。", Sum(View(3, good)));
        Assert.Equal("1 人減らすだけで良くなりそうな所は見つかりませんでした。", Sum(View(0)));
        Assert.Equal("止めました。まだどこも試していません。", Sum(View(null)));
        Assert.Equal(RestCapText.UnsettledText, Sum(View(3) with { Unsettled = true }));
        Assert.Null(Sum(View(3) with { Failed = true }));
    }

    /// <summary>s0 が 7 日続けて勤務、必要人数 1。「7 日に休 1 回」を足して、どの日も 1 人減らせば直る形にする。</summary>
    private static MagiViewModel NewVm()
    {
        var st = MinimalState.Build();
        var rest = ScheduleUtil.RestShiftIndex(st)!.Value;
        var work = 1 - rest;
        var board = new[] { Enumerable.Repeat(work, 7).ToArray(), Enumerable.Repeat(rest, 7).ToArray() };
        st = st with
        {
            Shifts = st.Shifts.Select((x, k) => k == work ? x with { Need1 = "1", Need2 = "" } : x).ToArray(),
            Cons1 = new[] { new C1Row("7", st.Shifts[rest].Kigou, "1") }, Schedule = board,
        };
        return new MagiViewModel { _state = st, _currentSchedule = board, _hydrated = true };
    }

    private static RestCapTrial.Solver Half(MagiViewModel vm, Action? onSpot = null)
    {
        var st0 = vm._state;
        return (st, _, b, before) =>
        {
            if (ReferenceEquals(st, st0)) return new RestCapTrial.Solved(b, before);
            onSpot?.Invoke();
            return new RestCapTrial.Solved(b, before with { WeightedScore = before.WeightedScore / 2 });
        };
    }

    [Fact]
    public async Task TriesTheSpotsAndLeavesStateAndBoardAlone()
    {
        var vm = NewVm();
        vm.NeedTrialSolverForTest = _ => Half(vm);
        var st = vm._state;
        var board = vm._currentSchedule!.Copy2D();
        vm.StartNeedTrial();
        await vm.LastNeedTrialTask!;
        var v = vm.NeedTrialViewNow()!;
        Assert.Equal(7, v.Total);
        Assert.Equal(7, v.Done);
        Assert.All(v.Rows, r => Assert.True(r.Helps));
        Assert.False(v.Running || v.Stale || v.Failed || v.Unsettled || vm.Ui.NeedTrialBusy);
        Assert.Same(st, vm._state);
        Assert.Equal(board, vm._currentSchedule);
        Assert.Equal(0, vm.UndoStackCount);
        var moved = board.Copy2D();
        moved[0][0] = board[1][0];
        vm._currentSchedule = moved;
        Assert.True(vm.NeedTrialViewNow()!.Stale);
    }

    [Fact]
    public async Task CancelKeepsFinishedSpots()
    {
        var vm = NewVm();
        var n = 0;
        using var second = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        vm.NeedTrialSolverForTest = _ => Half(vm, () => { if (++n == 2) { second.Set(); go.Wait(); } });
        vm.StartNeedTrial();
        Assert.True(second.Wait(10_000));
        vm.CancelDayTrials();
        go.Set();
        await vm.LastNeedTrialTask!;
        var v = vm.NeedTrialViewNow()!;
        Assert.Equal((1, 7, false), (v.Done, v.Total ?? -1, v.Running));
    }

    [Fact]
    public async Task UnsettledBoardSkipsTheSpotsAndMissingSolverFails()
    {
        var vm = NewVm();
        vm.NeedTrialSolverForTest = _ => (_, _, b, before) => new RestCapTrial.Solved(b, before with { WeightedScore = before.WeightedScore / 2 });
        vm.StartNeedTrial();
        await vm.LastNeedTrialTask!;
        Assert.True(vm.NeedTrialViewNow()!.Unsettled);
        Assert.Empty(vm.NeedTrialViewNow()!.Rows);
        vm.NeedTrialSolverForTest = _ => (_, _, _, _) => null;
        vm.StartNeedTrial();
        await vm.LastNeedTrialTask!;
        Assert.True(vm.NeedTrialViewNow()!.Failed);
    }

    [Fact]
    public void ReadyOnlyWhenSomeNeedIsPositive()
    {
        var vm = NewVm();
        vm.NeedTrialSolverForTest = _ => Half(vm);
        Assert.True(vm.NeedTrialReady());
        vm._state = vm._state! with { Shifts = vm._state.Shifts.Select(x => x with { Need1 = "" }).ToArray(), NeedDay1 = new Dictionary<string, string>() };
        Assert.False(vm.NeedTrialReady());
    }
}
