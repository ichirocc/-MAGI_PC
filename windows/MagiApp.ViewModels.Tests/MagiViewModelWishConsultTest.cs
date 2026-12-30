using MagiApp.ViewModels.Tests.TestSupport;
using MagiApp.ViewModels.Work;
using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels.Tests;

/// <summary>「相談すると良くなる希望」の文（Kotlin <c>WishConsultTest.texts</c>）と、試算の進み方（C# だけ）。</summary>
[Collection("OptimizationRepositoryState")]
public class MagiViewModelWishConsultTest
{
    public MagiViewModelWishConsultTest() { OptimizationRepository.SetRunning(false); OptimizationRepository.Clear(); }

    private static WishConsult.Row Row(int staff, int day, double drop, int shift = 1, int hard = 0, int hardControl = 0) =>
        new(new WishConsult.Cell(staff, day, shift), hardControl, hard, drop);

    [Fact]
    public void Texts()
    {
        const string d0 = "2026-01-01";
        string[] sy = { "休", "A" }, nm = { "山田", "鈴木", "佐藤" };
        Assert.Equal(108, WishConsultText.Seconds(81, 21, 4));
        Assert.Equal("希望 81件を1件ずつ外して前後3日を組み直し、勤務表が良くなるかを調べます（長くて約108秒）。", WishConsultText.Intro(81, 108));
        var rows = new[] { Row(2, 2, 0.12), Row(0, 1, 0.22), Row(1, 1, 0.24), Row(0, 3, 0.05) };
        var g = WishConsultText.Groups(rows);
        Assert.Equal(new[] { 1, 2 }, g.Select(x => x.Day));
        Assert.Equal("1/2(金)：要調整の重みが約24%減る", WishConsultText.Head(g[0], d0));
        Assert.Equal("どれか1件を相談：鈴木さん「A」 24%・山田さん「A」 22%", WishConsultText.People(g[0], nm, sy));
        Assert.Equal("相談する希望：佐藤さん「A」", WishConsultText.People(g[1], nm, sy));
        Assert.Empty(WishConsultText.Groups(new[] { Row(0, 1, 0.4, hard: 1) }));   // 必須が増える希望は出さない
        WishConsultView View(int total, params WishConsult.Row[] r) => new(r, total, Running: false, Stale: false, Failed: false);
        Assert.Null(WishConsultText.Summary(View(4, rows)));
        Assert.Null(WishConsultText.Summary(View(4, rows) with { Running = true }));
        Assert.Equal("途中で止めました（9件のうち 4件を試しました）。", WishConsultText.Summary(View(9, rows)));
        Assert.Equal("どの希望も、1件外すだけでははっきりとは良くなりませんでした。", WishConsultText.Summary(View(1, Row(0, 3, 0.05))));
        Assert.Equal("ほかに2日あります。効き目の大きい順に5日を出しています。", WishConsultText.Summary(View(7, Enumerable.Range(0, 7).Select(d => Row(0, d, 0.2)).ToArray())));
        Assert.Equal(RestCapText.UnsettledText, WishConsultText.Summary(View(3) with { Unsettled = true }));
        Assert.Equal("止めました。まだどの希望も試していません。", WishConsultText.Summary(View(3)));
    }

    /// <summary>休の希望 3 件。盤面はすべて休。</summary>
    private static MagiViewModel NewVm()
    {
        var st = MinimalState.Build();
        var rest = ScheduleUtil.RestShiftIndex(st)!.Value;
        var board = Enumerable.Range(0, 2).Select(_ => Enumerable.Repeat(rest, 7).ToArray()).ToArray();
        st = st with { Wishes = new Dictionary<string, int> { ["0,0"] = rest, ["0,3"] = rest, ["1,5"] = rest }, Schedule = board };
        return new MagiViewModel { _state = st, _currentSchedule = board, _hydrated = true };
    }

    /// <summary>何も変えない解き手。</summary>
    private static WishConsult.Solver Same(Action? onReleased = null, MagiViewModel? vm = null)
    {
        var st0 = vm?._state;
        return (st, _, b, _, _, _) => { if (!ReferenceEquals(st, st0)) onReleased?.Invoke(); return b; };
    }

    [Fact]
    public async Task TriesEveryWishAndLeavesStateAndBoardAlone()
    {
        var vm = NewVm();
        vm.WishConsultSolverForTest = _ => Same();
        var st = vm._state;
        var board = vm._currentSchedule!.Copy2D();
        vm.StartWishConsult();
        await vm.LastWishConsultTask!;
        var v = vm.WishConsultViewNow()!;
        Assert.Equal((3, 3), (v.Total, v.Done));
        Assert.All(v.Rows, r => Assert.False(r.Helps));
        Assert.False(v.Running || v.Stale || v.Failed || v.Unsettled || vm.Ui.WishConsultBusy);
        Assert.Same(st, vm._state);
        Assert.Equal(board, vm._currentSchedule);
        Assert.Equal(0, vm.UndoStackCount);
        vm._state = vm._state! with { Wishes = new Dictionary<string, int>() };
        Assert.True(vm.WishConsultViewNow()!.Stale);
        Assert.Empty(vm.WishConsultCells());
    }

    [Fact]
    public async Task CancelStopsAndAnotherTrialReplacesIt()
    {
        var vm = NewVm();
        using var started = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        vm.WishConsultSolverForTest = _ => Same(() => { started.Set(); go.Wait(); }, vm);
        vm.StartWishConsult();
        Assert.True(started.Wait(10_000));
        vm.CancelDayTrials();
        go.Set();
        Assert.False(vm.Ui.WishConsultBusy);
        await vm.LastWishConsultTask!;
        var v = vm.WishConsultViewNow()!;
        Assert.False(v.Running || v.Failed);
        Assert.True(v.Done < v.Total);
    }

    [Fact]
    public async Task MissingSolverFails()
    {
        var vm = NewVm();
        vm.WishConsultSolverForTest = _ => (_, _, _, _, _, _) => null;
        vm.StartWishConsult();
        await vm.LastWishConsultTask!;
        Assert.True(vm.WishConsultViewNow()!.Failed);
    }
}
