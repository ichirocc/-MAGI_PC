using MagiApp.ViewModels.Tests.TestSupport;
using MagiApp.ViewModels.Work;
using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels.Tests;

/// <summary>つくり終わったあとの自動の試算の進み方と止め方。</summary>
[Collection("OptimizationRepositoryState")]
public class MagiViewModelAutoTrialsTest
{
    public MagiViewModelAutoTrialsTest() { OptimizationRepository.SetRunning(false); OptimizationRepository.Clear(); }

    /// <summary>必要人数の試算だけが試せる形（<see cref="MagiViewModelNeedTrialTest"/> と同じ盤面）。</summary>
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
        return new MagiViewModel { _state = st, _currentSchedule = board, _hydrated = true, AutoTrialsWaitMsForTest = 0 };
    }

    [Fact]
    public async Task RunsWithoutAPressAndLeavesStateAndBoardAlone()
    {
        var vm = NewVm();
        vm.NeedTrialSolverForTest = _ => (_, _, b, before) => new RestCapTrial.Solved(b, before);
        var st = vm._state;
        var board = vm._currentSchedule!.Copy2D();
        vm.StartAutoTrials();
        await vm.LastAutoTrialsTask!;
        Assert.NotNull(vm.NeedTrialViewNow());
        Assert.False(vm.Ui.NeedTrialBusy);
        Assert.Same(st, vm._state);
        Assert.Equal(board, vm._currentSchedule);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("自動の試算 終了") && l.Contains(NeedTrialText.Title));
    }

    [Fact]
    public async Task PressingStopAlsoStopsTheRest()
    {
        var vm = NewVm();
        using var started = new ManualResetEventSlim();
        vm.NeedTrialSolverForTest = stop => (_, _, _, _) => { started.Set(); SpinWait.SpinUntil(stop, 10_000); return null; };
        vm.StartAutoTrials();
        Assert.True(await Task.Run(() => started.Wait(10_000)));
        vm.CancelDayTrials();
        await vm.LastAutoTrialsTask!;
        Assert.False(vm.Ui.NeedTrialBusy);
        Assert.DoesNotContain(vm.Ui.OpLog, l => l.Contains("自動の試算 終了"));
    }

    [Fact]
    public async Task StopsWhenTheTimeIsUp()
    {
        var vm = NewVm();
        vm.AutoTrialsMaxMsForTest = 200;
        vm.NeedTrialSolverForTest = stop => (_, _, _, _) => { SpinWait.SpinUntil(stop, 10_000); return null; };
        vm.StartAutoTrials();
        await vm.LastAutoTrialsTask!;
        Assert.False(vm.Ui.NeedTrialBusy);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("途中で止めた"));
    }

    [Fact]
    public void LogNamesWhatRanAndWhyItStopped()
    {
        Assert.Equal("自動の試算 終了 12秒: A・B", MagiViewModel.AutoTrialsLog(12, new[] { "A", "B" }, null));
        Assert.EndsWith("なし（途中で止めた: 180秒たった）", MagiViewModel.AutoTrialsLog(0, Array.Empty<string>(), "180秒たった"));
    }
}
