using MagiApp.ViewModels.Services;
using MagiApp.ViewModels.Work;
using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels.Tests;

/// <summary>
/// [S6] 「設定を緩めたら」試算と確定の VM（<c>MagiViewModel.RelaxTrial.cs</c>、<c>docs/s6_relax_trial.md</c> §6・§8・§12）。
/// 実データ（2026-10、氏名は伏せ字）: 組 {職員11 Cｵ, 職員10 Pｼ}、5→4。
/// </summary>
[Collection("OptimizationRepositoryState")]
public class MagiViewModelRelaxTrialTest : IDisposable
{
    private readonly List<string> _dirs = new();

    public MagiViewModelRelaxTrialTest()
    {
        OptimizationRepository.SetRunning(false);
        OptimizationRepository.Clear();
    }

    public void Dispose()
    {
        foreach (var dir in _dirs)
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best-effort cleanup */ }
        }
    }

    private sealed class NoOptimize : IOptimizationService
    {
        public Task<V6FinalPort.ActionResult> OptimizeAsync(MagiState state, int[][] schedule, int secondsRaw, int? workers, bool softPolish,
            V6Algorithm requestedAlgorithm, bool allowImpossible, Action<string, ViolationReport?, long, long>? onProgress, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<int[][]> SoftPolishAsync(MagiState state, int[][] schedule, int seconds, CancellationToken cancellationToken, Action<string>? onLine = null) =>
            throw new NotSupportedException();
    }

    private static readonly MagiState Oct = StateJsonSerializer.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "oct2026_grid_state.json")));

    private MagiViewModel NewVm()
    {
        var dir = Path.Combine(Path.GetTempPath(), "magi-vm-relax-test-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        var vm = new MagiViewModel(new NoOptimize())
        {
            DataDir = dir, _state = Oct, _currentSchedule = Oct.Schedule.Select(r => r.ToArray()).ToArray(),
        };
        vm._hydrated = true;
        vm.Ui.BestHard = 5;
        return vm;
    }

    private static async Task<RelaxToken> Found(MagiViewModel vm)
    {
        vm.StartRelaxTrial();
        Assert.True(vm.Ui.RelaxSearching);
        await vm.LastRelaxTrialTask!;
        Assert.False(vm.Ui.RelaxSearching);
        return Assert.IsType<RelaxToken>(vm.RelaxTrialFor());
    }

    [Fact]
    public async Task ConfirmReproducesTheTrialAndOneUndoRestoresSettingsAndBoard()
    {
        var vm = NewVm();
        var st0 = vm._state!;
        var b0 = vm._currentSchedule!.Copy2D();
        var token = await Found(vm);
        Assert.Equal(1, token.Result.Relaxes.Count);   // [Android 3.727.111] 緩める上限は Cｵ の 1 件で足りる
        var undo0 = vm.UndoStackCount;

        Assert.IsType<RelaxApproval.Verdict.Applied>(vm.RelaxAndApply(token));

        Assert.Equal(undo0 + 1, vm.UndoStackCount);
        Assert.Equal(4, UnifiedViolationChecker.Check(vm._state!, vm._currentSchedule!.Copy2D()).Hard);
        Assert.Equal("1", vm._state!.StaffRange["10,6"].Hi);
        Assert.Equal("設定を緩めて手順を適用しました: 必須違反 5 → 4。元に戻すで設定と勤務表をまとめて戻せます。", vm.RelaxDoneLine());
        Assert.True(vm.Ui.RelaxedBoard);
        Assert.Equal("設定を緩めて手順を適用しました（元に戻せます）", vm.Ui.OpNotice!.Text);
        Assert.True(vm.Ui.OpNotice.Undoable);

        vm.Undo();
        Assert.False(vm.Ui.RelaxedBoard);
        Assert.Same(st0, vm._state);
        Assert.Equal(b0, vm._currentSchedule);
        Assert.Null(vm.RelaxDoneLine());
    }

    [Fact]
    public async Task StaleDataRefusesButRunSettingsDoNot()
    {
        var vm = NewVm();
        var token = await Found(vm);
        vm.Ui.BudgetSec = vm.Ui.BudgetSec + 10;   // 実行設定は鮮度に含めない
        Assert.NotNull(vm.RelaxTrialFor());

        var b = vm._currentSchedule!.Copy2D();
        b[0][0] = b[0][0] == 0 ? 1 : 0;
        vm._currentSchedule = b;
        var undo0 = vm.UndoStackCount;
        Assert.Null(vm.RelaxTrialFor());
        Assert.Same(RelaxApproval.Verdict.Stale, vm.RelaxAndApply(token));
        Assert.Equal(undo0, vm.UndoStackCount);
        Assert.Same(Oct, vm._state);
    }

    [Fact]
    public async Task MovesThatDoNotReproduceTheTrialAreRefused()
    {
        var vm = NewVm();
        var token = await Found(vm);
        var bad = token with { Result = token.Result with { Moves = token.Result.Moves.Take(1).ToList() } };
        var b0 = vm._currentSchedule!.Copy2D();
        var undo0 = vm.UndoStackCount;

        Assert.Same(RelaxApproval.Verdict.NotReproduced, vm.RelaxAndApply(bad));

        Assert.Equal(undo0, vm.UndoStackCount);
        Assert.Same(Oct, vm._state);
        Assert.Equal(b0, vm._currentSchedule);
    }

    [Fact]
    public async Task ApprovalFlowNeedsAReasonAndAppliesOnce()
    {
        var vm = NewVm();
        await Found(vm);
        vm.OpenRelaxFlow();
        Assert.Equal(RelaxApproval.Step.R1, vm.Ui.RelaxFlow!.Step);
        vm.RelaxFlowNext();
        vm.RelaxFlowNext();
        Assert.Equal(RelaxApproval.Step.R3, vm.Ui.RelaxFlow!.Step);
        var undo0 = vm.UndoStackCount;
        vm.ApproveRelax("  ");
        Assert.Equal(RelaxApproval.Step.R3, vm.Ui.RelaxFlow!.Step);
        Assert.Equal(undo0, vm.UndoStackCount);
        vm.ApproveRelax("師長と確認済み");
        Assert.Equal(RelaxApproval.Step.R5, vm.Ui.RelaxFlow!.Step);
        Assert.Equal(4, vm.Ui.RelaxFlow.PostHard);
        Assert.NotNull(vm.Ui.RelaxFlow.DecisionId);
        Assert.Equal(undo0 + 1, vm.UndoStackCount);
        vm.ApproveRelax("師長と確認済み");
        Assert.Equal(undo0 + 1, vm.UndoStackCount);
    }

    [Fact]
    public async Task ApprovalFlowOnStaleDataEndsWithoutChange()
    {
        var vm = NewVm();
        await Found(vm);
        vm.OpenRelaxFlow();
        var b = vm._currentSchedule!.Copy2D();
        b[0][0] = b[0][0] == 0 ? 1 : 0;
        vm._currentSchedule = b;
        vm.RelaxFlowNext();
        Assert.Equal(RelaxApproval.Step.R4, vm.Ui.RelaxFlow!.Step);
        Assert.Equal(RelaxApproval.EndReason.Stale, vm.Ui.RelaxFlow.End);
        Assert.Same(Oct, vm._state);
    }

    [Fact]
    public void CancelRelaxTrialStopsWithoutAResult()
    {
        var vm = NewVm();
        vm.StartRelaxTrial();
        vm.CancelRelaxTrial();
        Assert.False(vm.Ui.RelaxSearching);
        Assert.Null(vm.RelaxTrialFor());
    }

    [Fact]
    public void TextNamesTheSetAndTheMoves()
    {
        var board = Oct.Schedule.Select(r => r.ToArray()).ToArray();
        var ui = new UiState
        {
            StaffNames = Oct.StaffList.Select(s => s.Name).ToList(),
            ShiftSymbols = Oct.Shifts.Select(s => s.Kigou).ToList(),
            Schedule = Oct.Schedule,
            ViolationCellFamilies = UnifiedViolationChecker.Check(Oct, board).CellFamilies,
            StartDate = Oct.StartDate,
        };
        var r = (RelaxTrial.Result)RelaxTrial.FirstWall(Oct, board);
        var t = NextActionGuide.RelaxTrialTextOf(r, ui, Label);
        Assert.Equal(new[] { "職員11 Cｵ 上限 0回→1回まで" }, t.Rows.Select(x => x.Split('（')[0]));
        Assert.Equal("今の勤務表に合わせて上限を上げます。そのうえでこの組を例外として緩めると、必須違反が 1件減る見込みです。", t.Lead);
        Assert.StartsWith("職員10 ", t.Title);
        Assert.EndsWith("禁止の並び", t.Title);
        Assert.True(t.MoveLines.Count > 0 && t.MoveLines.All(l => l.Contains('→')));
        Assert.Equal(r.Moves.Count, t.MoveLines.Sum(l => l.Count(c => c == '→')) + t.OtherMoves);
        // 窓の外の手も全件が読める（畳むだけで隠さない）
        Assert.Equal(t.OtherMoves, t.OtherMoveLines.Sum(l => l.Count(c => c == '→')));
        Assert.True(t.OtherMoves > 0 && t.OtherMoveLines.All(l => { var head = l[..l.IndexOf('　')]; var d = int.Parse(head[(head.IndexOf('/') + 1)..]) - 1; return d < r.WindowFirst || d > r.WindowLast; }));
        Assert.Equal("例外として上限を緩める候補：職員10 10/8〜10/9 禁止の並び", t.DialogTitle);
        Assert.Equal("必須違反：5件 → 4件", t.HardLine);
        var people = r.Prerequisite.Concat(r.Relaxes).Select(x => x.Staff).Concat(r.Moves.Select(m => m.Staff)).Distinct().Count();
        Assert.Equal($"変わるもの: 設定4つ、{people}人の勤務、{r.Moves.Count}か所", t.ScaleLine);
        Assert.Equal(3, t.PrerequisiteRows.Count);
        Assert.True(t.PrerequisiteRows[0].Contains("（10/") && t.MoveLines[0].StartsWith("10/7　"), t.PrerequisiteRows[0]);
        Assert.Equal("この禁止の並びを解消できます。他の必須違反 4件は残ります。", t.SolveNote);
        Assert.Equal("設定を緩めて手順を適用しました: 必須違反 5 → 4。元に戻すで設定と勤務表をまとめて戻せます。", NextActionGuide.RelaxDoneLine(r.H0, r.Rr));
        var c = NextActionGuide.RelaxCardTextOf(r, ui, Label);
        Assert.Equal("職員10 10/8〜10/9の禁止の並び（必須 5件中 1件）は、個人の上限0を例外で緩めると解消できる見込みです", c.Headline);
        Assert.Equal("希望を残したまま、設定と勤務表を手順で変えられます", c.Body);
        Assert.Equal("残りの必須違反 4件はそのまま残ります", c.Note);
        Assert.Null(NextActionGuide.RelaxCardTextOf(r with { Rr = 0 }, ui, Label).Note);
    }

    /// <summary>族名は下流の語彙（AnalysisView.BreakdownLabels）を UI 層から受けるので、ここでは同じ語彙の写しを渡す。</summary>
    private static readonly Dictionary<string, string> Labels = new()
        { ["c3n"] = "禁止の並び", ["c3w"] = "希望の前日の禁止", ["pref"] = "希望と違う勤務", ["groupViol"] = "担当外シフト" };
    private static string Label(string f) => Labels.GetValueOrDefault(f, f);
}
