using MagiApp.ViewModels.Tests.TestSupport;
using MagiApp.ViewModels.Work;
using MagiEngine.Model;
using MagiEngine.V6;
using Kind = MagiEngine.V6.FreeDayFloor.Kind;
using Span = MagiEngine.V6.FreeDayFloor.Span;

namespace MagiApp.ViewModels.Tests;

/// <summary>「指定シフト以外の日」が残る理由の文（Kotlin <c>FreeDayFloorTest</c>）と、調べ方の進み（C# だけ）。</summary>
[Collection("OptimizationRepositoryState")]
public class MagiViewModelFreeDayFloorTest
{
    public MagiViewModelFreeDayFloorTest() { OptimizationRepository.SetRunning(false); OptimizationRepository.Clear(); }

    [Fact]
    public void HeadSaysOnlyWhatIsProven()
    {
        Assert.Equal("最少でも 7日 は残ります", FreeDayFloorText.Head(8, new(7, 7)));
        Assert.Contains("多くて 1日", FreeDayFloorText.Detail(8, new(7, 7)));
        Assert.Equal("いまの 10日 が最少です", FreeDayFloorText.Head(10, new(10, 10)));
        Assert.Equal("0日 にできます", FreeDayFloorText.Head(1, new(0, 0)));
        Assert.Equal("最少は 3〜12日 の間です", FreeDayFloorText.Head(15, new(3, 12)));
    }

    [Fact]
    public void RowSaysDaysOnlyWhenItSurelyHelps()
    {
        var bas = new Span(7, 7);
        string V(Span? s, Span? b = null) => FreeDayFloorText.RowValue(b ?? bas, new(Kind.Wish, s));
        Assert.Equal("0日", V(new(0, 0)));
        Assert.Equal("5日以下", V(new(2, 5)));
        Assert.Equal("変わらない", V(new(7, 7)));
        Assert.Equal("分かりませんでした", V(new(5, 7)));
        Assert.Equal("分かりませんでした", V(null));
        Assert.Equal("分かりませんでした", V(new(12, 12), new(3, 12)));
        Assert.False(FreeDayFloorText.Helps(new(3, 12), new(Kind.Wish, new(5, 5))));
        Assert.True(FreeDayFloorText.Helps(bas, new(Kind.Wish, new(2, 5))));
    }

    [Fact]
    public void RowsOpenTheirOwnSettings() =>
        Assert.Equal(new (int, string?)[] { (2, "yr_ws1"), (0, null), (2, "yr_cons"), (2, "yr_count") },
            FreeDayFloor.Kinds.Select(FreeDayFloorText.Landing).Select(l => (l.Scope, l.Section)));

    /// <summary>s0 が 7 日続けて勤務、「毎週 2 日は勤務以外」、必要人数 1、希望 1 件。</summary>
    private static MagiViewModel NewVm()
    {
        var st = MinimalState.Build();
        var rest = ScheduleUtil.RestShiftIndex(st)!.Value;
        var work = 1 - rest;
        var board = new[] { Enumerable.Repeat(work, 7).ToArray(), Enumerable.Repeat(rest, 7).ToArray() };
        st = st with
        {
            Shifts = st.Shifts.Select((x, k) => k == work ? x with { Need1 = "1", Need2 = "" } : x).ToArray(), Wishes = new Dictionary<string, int> { ["0,0"] = work },
            ConsFreeDay = new[] { new FreeDayRow(st.Groups[0].Kigou, new[] { st.Shifts[work].Kigou }, "毎週", "2") }, Schedule = board,
        };
        var vm = new MagiViewModel { _state = st, _currentSchedule = board, _hydrated = true };
        vm.Ui.Breakdown = UnifiedViolationChecker.Check(st, board).Breakdown;
        return vm;
    }

    [Fact]
    public async Task ShowsTheMinimumThenTheCausesAndLeavesStateAlone()
    {
        var vm = NewVm();
        vm.FreeFloorSolverForTest = _ => (_, _, cap, _, _) => new(cap < 0 ? new(2, 2) : new(1, 1), 0);
        Assert.True(vm.FreeFloorReady());
        var st = vm._state;
        var board = vm._currentSchedule!.Copy2D();
        vm.StartFreeFloor();
        await vm.LastFreeFloorTask!;
        var v = vm.FreeFloorViewNow()!;
        Assert.Equal(new Span(2, 2), v.Span);
        Assert.Equal(new[] { Kind.Need, Kind.Wish }, v.Rows.Select(r => r.Kind));
        Assert.False(v.Running || v.Stale || v.Failed || v.Stopped || vm.Ui.FreeFloorBusy);
        Assert.Same(st, vm._state);
        Assert.Equal(board, vm._currentSchedule);
        Assert.Equal(0, vm.UndoStackCount);
        var moved = board.Copy2D();
        moved[0][0] = board[1][0];
        vm._currentSchedule = moved;
        Assert.True(vm.FreeFloorViewNow()!.Stale);
    }

    [Fact]
    public async Task CancelKeepsWhatIsKnown()
    {
        var vm = NewVm();
        using var second = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        vm.FreeFloorSolverForTest = _ => (_, _, cap, _, _) => { if (cap >= 0) { second.Set(); go.Wait(); } return new(new(2, 2), 0); };
        vm.StartFreeFloor();
        Assert.True(second.Wait(10_000));
        vm.CancelDayTrials();
        go.Set();
        await vm.LastFreeFloorTask!;
        var v = vm.FreeFloorViewNow()!;
        Assert.Empty(v.Rows);
        Assert.True(v.Stopped && !v.Running);
    }

    [Fact]
    public async Task MissingAnswerFailsAndNoShortageHidesTheCard()
    {
        var vm = NewVm();
        vm.FreeFloorSolverForTest = _ => (_, _, _, _, _) => null;
        vm.StartFreeFloor();
        await vm.LastFreeFloorTask!;
        Assert.True(vm.FreeFloorViewNow()!.Failed);
        vm.Ui.Breakdown = new Dictionary<string, int>();
        Assert.False(vm.FreeFloorReady());
    }
}
