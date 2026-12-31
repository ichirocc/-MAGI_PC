using MagiApp.ViewModels.Tests.TestSupport;
using MagiEngine;
using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels.Tests;

/// <summary>CP-SAT（OR-Tools）は既定で止めておく（エンジンのテストと同じ）。使うテストだけが <see cref="CpsatCollection"/> に入って入れる。</summary>
internal static class CpsatOffByDefault
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Off() => CpsatBridge.ForceUnavailable = true;
}

/// <summary>CP-SAT の入り切りはプロセス全体のもの＝ほかのテストと並べて走らせない。</summary>
[CollectionDefinition(nameof(CpsatCollection), DisableParallelization = true)]
public class CpsatCollection { }

/// <summary>［グループ内の回数をそろえる］（<see cref="MagiViewModel.EqualizeAndResolve"/>）と必須違反の原因の札（C# のみ＝Kotlin の画面モデルにはホストのテストが無い）。</summary>
[Collection(nameof(CpsatCollection))]
public class EqualizeAndResolveTest : IDisposable
{
    public EqualizeAndResolveTest() => CpsatBridge.ForceUnavailable = false;
    public void Dispose() => CpsatBridge.ForceUnavailable = true;

    /// <summary>1 人目が前半 A・後半 休、2 人目が全日 休。<paramref name="group2"/> が 0 なら同じグループ。</summary>
    private static MagiViewModel Vm(int group2)
    {
        var sched = new[] { Enumerable.Range(0, 14).Select(j => j < 8 ? 1 : 0).ToArray(), new int[14] };
        var st = MinimalState.Build(startDate: "2026-12-01", endDate: "2026-12-14",
            groups: new List<Group> { new("G0", "G0"), new("G1", "G1") },
            staffList: new List<Staff> { new("職員A", 0), new("職員B", group2) }, schedule: sched.Select(r => (IReadOnlyList<int>)r).ToList());
        var vm = new MagiViewModel { _state = st, _currentSchedule = sched, EqualizeResolveSec = 3.0 };
        vm.Ui.EngineRan = true; vm.Ui.HasResult = true;
        vm.Ui.StopSummary = new V6FinalPort.StopSummary(true, V6FinalPort.StopKind.NormalStall, 10, 60, 5, 1);
        return vm;
    }

    [Fact]
    public async Task KeepsTheEvenedCountsAndLeavesOneUndoStep()
    {
        var vm = Vm(0);

        vm.EqualizeAndResolve();
        Assert.True(vm.Ui.Running && vm.Ui.Equalizing && vm.BuildingNow());
        Assert.Equal(CellSheetLogic.GroupEqualizeResolving, vm.Ui.Message);
        await vm.LastEqualizeResolveTask!;

        Assert.StartsWith("回数をそろえて組み直しました: グループ内の回数のばらつき ", vm.Ui.Message);
        Assert.Single(vm._currentSchedule!.Select(r => r.Count(k => k == 1)).Distinct());   // 2 人の回数が同じ
        Assert.False(vm.Ui.Running || vm.Ui.Equalizing);
        Assert.True(vm.Ui.EngineRan);
        Assert.Null(vm.Ui.StopSummary);   // 前の作成の説明は残さない
        Assert.Equal(1, vm.UndoStackCount);
        vm.Undo();
        Assert.Equal(new[] { 8, 0 }, vm._currentSchedule!.Select(r => r.Count(k => k == 1)));
    }

    [Fact]
    public async Task NoGroupToCompareLeavesTheBoardAndTheResultCards()
    {
        var vm = Vm(1);
        var before = vm._currentSchedule!.Copy2D();

        vm.EqualizeAndResolve();
        await vm.LastEqualizeResolveTask!;

        Assert.Equal(CellSheetLogic.GroupEqualizeNoTarget, vm.Ui.Message);
        Assert.Equal(before, vm._currentSchedule);
        Assert.Equal(0, vm.UndoStackCount);
        Assert.NotNull(vm.Ui.StopSummary);
        Assert.False(vm.Ui.Running || vm.Ui.Equalizing);
    }

    [Fact]
    public async Task StoppingGivesTheBoardBack()
    {
        var vm = Vm(0);
        var before = vm._currentSchedule!.Copy2D();

        vm.EqualizeAndResolve();
        vm.Stop();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.LastEqualizeResolveTask!);

        Assert.Equal(CellSheetLogic.GroupEqualizeResolveStopped, vm.Ui.Message);
        Assert.Equal(before, vm._currentSchedule);
        Assert.Equal(0, vm.UndoStackCount);
        Assert.False(vm.Ui.Running || vm.Ui.Equalizing);
    }

    /// <summary>［目安の回数に近づける］: 目安 7 回へ 2 人とも寄せ、元に戻すの段は 1 つ。目安が無ければ盤面も段も変えない。</summary>
    [Theory]
    [InlineData("7")]
    [InlineData("")]
    public async Task ApproachesTheTargetsAndLeavesOneUndoStep(string target)
    {
        var sched = new[] { Enumerable.Range(0, 14).Select(j => j < 9 ? 1 : 0).ToArray(), Enumerable.Range(0, 14).Select(j => j < 5 ? 1 : 0).ToArray() };
        var st = MinimalState.Build(startDate: "2026-12-01", endDate: "2026-12-14", groups: new List<Group> { new("G0", "G0") },
            staffList: new List<Staff> { new("職員A", 0), new("職員B", 0) }, groupShiftApt: new[] { new[] { "", target } }, schedule: sched.Select(r => (IReadOnlyList<int>)r).ToList());
        var vm = new MagiViewModel { _state = st, _currentSchedule = sched, TargetCountSec = 3.0 };
        vm.Ui.HasResult = true;

        vm.ApproachTargetCounts(f => f);
        Assert.True(vm.Ui.Running && vm.Ui.Equalizing && vm.Ui.AimingTarget && vm.BuildingNow());
        Assert.Equal(CellSheetLogic.TargetCountResolving, vm.Ui.Message);
        await vm.LastEqualizeResolveTask!;

        Assert.False(vm.Ui.Running || vm.Ui.Equalizing || vm.Ui.AimingTarget);
        if (target.Length == 0) { Assert.Equal(CellSheetLogic.TargetCountNoTarget, vm.Ui.Message); Assert.Equal(0, vm.UndoStackCount); return; }
        Assert.StartsWith("目安の回数に近づけて組み直しました: apt 4→0回", vm.Ui.Message);
        Assert.Equal(new[] { 7, 7 }, vm._currentSchedule!.Select(r => r.Count(k => k == 1)));
        Assert.Equal(1, vm.UndoStackCount);
        vm.Undo();
        Assert.Equal(new[] { 9, 5 }, vm._currentSchedule!.Select(r => r.Count(k => k == 1)));
    }

    /// <summary>原因の札は、求めた盤面と条件のまま（終わり方の説明がある）間だけ出す。条件を変えると消える。</summary>
    [Fact]
    public async Task HardCausesAreShownOnlyForTheBoardTheyExplain()
    {
        SynchronizationContext.SetSynchronizationContext(null);   // 画面へ返す処理をその場で動かす（await のあとに確かめるため）
        var board = new[] { new int[7], new int[7] };
        var st = MinimalState.Build(staffList: new List<Staff> { new("職員A", 0), new("職員B", 0) },
            schedule: board.Select(r => (IReadOnlyList<int>)r).ToList(), needDay1: new Dictionary<string, string> { ["1,0"] = "3" });
        var vm = new MagiViewModel { _state = st, _currentSchedule = board };
        vm.Ui.HasResult = true;
        vm.Ui.Schedule = board.Select(r => (IReadOnlyList<int>)r.ToList()).ToList();

        vm.ExplainHardCauses(st, board, 1);
        await vm.LastHardCauseTask!;
        Assert.Empty(vm.Ui.HardCauses);   // 終わり方の説明が無い＝条件を変えたあと

        vm.Ui.StopSummary = new V6FinalPort.StopSummary(true, V6FinalPort.StopKind.HardFloorProven, 10, 60, 5, 1);
        vm.ExplainHardCauses(st, board, 1);
        await vm.LastHardCauseTask!;
        Assert.Contains("の必要人数を満たせない", vm.Ui.HardCauses[0].Title);
        Assert.Contains("必要人数: A 3人", vm.Ui.HardCauses[0].Lines);
        Assert.Equal(HardCauseText.WishAdviceNone, vm.Ui.WishAdvice?.Lead);   // 希望が無い＝外しても減らない

        vm.Ui.StopSummary = null;
        Assert.Empty(vm.Ui.HardCauses);
        Assert.Null(vm.Ui.WishAdvice);
    }
}
