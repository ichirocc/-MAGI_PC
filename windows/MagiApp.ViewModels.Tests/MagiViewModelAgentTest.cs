using MagiApp.ViewModels.Services;
using MagiApp.ViewModels.Tests.TestSupport;
using MagiApp.ViewModels.Work;
using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels.Tests;

/// <summary>代行役（AX）の VM: 作成の直後だけ回り、当てた手は元に戻す 1 回で戻り、同じ盤面では回し直さない（C# の配線の確認）。</summary>
[Collection("OptimizationRepositoryState")]
public class MagiViewModelAgentTest : IDisposable
{
    private const int REST = 0, A = 1;
    private readonly List<string> _dirs = new();

    public MagiViewModelAgentTest()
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

    /// <summary>1 日目は A が 0 人（不足 1）、2 日目は A が 2 人（過剰 1）。s0 の 2 日を入れ替えれば両方消える。</summary>
    private static MagiState State() => new(
        StartDate: "2026-01-01", EndDate: "2026-01-02",
        Shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("A", "A", "1", "1") },
        Groups: new List<Group> { new("G", "G") },
        StaffList: new List<Staff> { new("s0", 0), new("s1", 0) },
        Use2Patterns: true,
        GroupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1 } },
        GroupShiftApt: new List<IReadOnlyList<string>> { new List<string> { "", "" } },
        Schedule: new List<IReadOnlyList<int>> { new List<int> { REST, A }, new List<int> { REST, A } },
        Wishes: new Dictionary<string, int>(), StaffRange: new Dictionary<string, MagiEngine.Model.Range>(),
        NeedDay1: new Dictionary<string, string>(), NeedDay2: new Dictionary<string, string>(),
        Cons1: new List<C1Row>(), Cons2: new List<C2Row>(),
        Cons3: new List<C3Row>(), Cons3n: new List<C3Row>(), Cons3m: new List<C3Row>(), Cons3mn: new List<C3Row>(),
        Cons41: new List<C41Row>(), Cons42: new List<C42Row>(),
        SkillGroups: new List<Group>(), Cons41s: new List<C41Row>(), Cons42s: new List<C42Row>(),
        ShiftColors: new Dictionary<string, string>(), Extras: new Dictionary<string, System.Text.Json.JsonElement>());

    private MagiViewModel NewVm(IOptimizationService? service = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "magi-vm-agent-test-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        var st = State();
        var vm = new MagiViewModel(service ?? new EngineOptimizationService()) { DataDir = dir, _state = st, _currentSchedule = st.Schedule.Select(r => r.ToArray()).ToArray() };
        vm._hydrated = true;
        vm.Ui.HasResult = true;
        vm.Ui.EngineRan = true;
        vm.Ui.BestHard = 1;
        vm.Ui.Running = true; vm.MaybeRunAgent();   // 作成が終わった瞬間を通す（画面は Running の変化で呼ぶ）
        vm.Ui.Running = false; vm.Ui.AgentAuto = false; vm.MaybeRunAgent(); vm.Ui.AgentAuto = true;
        return vm;
    }

    [Fact]
    public void DoesNotRunAfterTheSettingsChangedSinceCreation()
    {
        var vm = NewVm();
        vm._state = vm._state! with { Use2Patterns = false };
        vm.MaybeRunAgent();
        Assert.Null(vm.LastAgentTask);
    }

    [Fact]
    public void AppliesSafeMovesAfterCreationAndUndoesInOneStep()
    {
        var vm = NewVm();
        var ui = new QueuedSyncContext();
        ui.Run(() =>
        {
            vm.MaybeRunAgent();
            Assert.True(vm.Ui.AgentRunning);
            ui.RunUntil(vm.LastAgentTask!);
        });
        Assert.False(vm.Ui.AgentRunning);
        var rec = vm.Ui.AgentRecord!;
        Assert.NotEmpty(rec.Steps);
        Assert.Equal(1, rec.HardBefore);
        Assert.Equal(0, rec.HardAfter);
        Assert.Equal(0, UnifiedViolationChecker.Check(vm._state!, vm._currentSchedule!).Hard);
        Assert.Equal(AgentText.Notice(rec), vm.Ui.OpNotice?.Text);   // [Android 3.727.1] 通知はカードの文を繰り返さない
        vm.UndoAgent();
        Assert.Null(vm.Ui.AgentRecord);
        Assert.Equal(new[] { REST, A }, vm._currentSchedule![0]);
    }

    [Fact]
    public void DoesNotRunWhenOffNotAfterCreationOrSeenBefore()
    {
        var off = NewVm(); off.Ui.AgentAuto = false;
        off.MaybeRunAgent();
        Assert.Null(off.LastAgentTask);
        var notRan = NewVm(); notRan.Ui.EngineRan = false;
        notRan.MaybeRunAgent();
        Assert.Null(notRan.LastAgentTask);
        notRan.AgentDecisionApproved();   // 承認のあとは作成を待たずに回る
        notRan.MaybeRunAgent();
        Assert.NotNull(notRan.LastAgentTask);
    }

    /// <summary>「全員がそろう日」で選んだ盤面は、必須違反が残っていても代行が動かさない（元に戻す 1 回で戻る）。</summary>
    [Fact]
    public async Task DoesNotRunOnABoardThePersonChose()
    {
        var vm = NewVm();
        vm.ReplaceBoard(vm._state!, new[] { new[] { REST, A }, new[] { REST, REST } }, "全員がそろう日");
        await vm.LastApplyAlternativeTask!;
        Assert.True(vm.Ui.EngineRan && vm.Ui.BestHard > 0);
        vm.MaybeRunAgent();
        Assert.Null(vm.LastAgentTask);
        vm.Undo();
        Assert.Equal(new[] { REST, A }, vm._currentSchedule![1]);
    }

    /// <summary>下書きは作成の出発点なので、代行は始めない（Android 2026-10-25・版なし）。承認のあとの再開は止めない。</summary>
    [Fact]
    public void DoesNotRunOnADraft()
    {
        var vm = NewVm();
        vm.Ui.DraftStage = true;
        vm.MaybeRunAgent();
        Assert.Null(vm.LastAgentTask);
        vm.AgentDecisionApproved();
        vm.MaybeRunAgent();
        Assert.NotNull(vm.LastAgentTask);
    }

    /// <summary>渡された盤面をそのまま返す計算（必須違反を残して終わった回を作る）。</summary>
    private sealed class SameBoardService : IOptimizationService
    {
        public Task<V6FinalPort.ActionResult> OptimizeAsync(
            MagiState state, int[][] schedule, int secondsRaw, int? workers, bool softPolish,
            V6Algorithm requestedAlgorithm, bool allowImpossible,
            Action<string, ViolationReport?, long, long>? onProgress, CancellationToken cancellationToken) =>
            Task.FromResult(new V6FinalPort.ActionResult(
                Schedule: schedule, Report: UnifiedViolationChecker.Check(state, schedule), Phase: "test:Fake",
                BusyDetail: new V6FinalPort.BusyDetail("Fake", "2名 x 2日", "HARD 1件"), Logs: Array.Empty<MirrorLog>()));

        public Task<int[][]> SoftPolishAsync(MagiState state, int[][] schedule, int seconds, CancellationToken cancellationToken, Action<string>? onLine = null) => Task.FromResult(schedule);
    }

    /// <summary>画面（MainWindow）と同じ呼び方: この 4 つのどれかが変わった瞬間に呼ぶ。</summary>
    private static void Wire(MagiViewModel vm) => vm.Ui.PropertyChanged += (_, e) =>
    {
        if (e.PropertyName is nameof(UiState.Running) or nameof(UiState.EngineRan) or nameof(UiState.BestHard) or nameof(UiState.CheckRev)) vm.MaybeRunAgent();
    };

    /// <summary>どの作り方のあとでも、必須違反が残れば始まる（Running は編集のガードが開いてから下ろす）。</summary>
    [Theory]
    [InlineData("作成")]
    [InlineData("仕上げ")]
    [InlineData("バックグラウンド")]
    public async Task StartsAfterEveryKindOfRun(string kind)
    {
        var vm = NewVm(new SameBoardService());
        Wire(vm);
        switch (kind)
        {
            case "作成": vm.RunV6FullOptimizeThroughSheet(); await vm.LastRunOptimizeTask!; break;
            case "仕上げ": vm.RunSoftPolish(); await vm.LastRunSoftPolishTask!; break;
            default: vm.RunInBackground(); await vm.LastRunInBackgroundTask!; break;
        }
        Assert.NotNull(vm.LastAgentTask);
        await vm.LastAgentTask!;
        Assert.Equal(0, UnifiedViolationChecker.Check(vm._state!, vm._currentSchedule!).Hard);
    }

    /// <summary>代行が手を当てたあとの違反チェックを待ってから、直したあとの件数で知らせる（旧: チェックの「実行中」を次の作成と取り違え、知らせが出なかった）。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnnouncesTheEndAfterTheAgentAppliedItsMoves(bool background)
    {
        var vm = NewVm(new SameBoardService());
        Wire(vm);
        var notices = new List<RunDoneNotice>();
        vm.RunFinished += n => { Assert.False(vm.Ui.Running); notices.Add(n); };
        var ui = new QueuedSyncContext();
        ui.Run(() =>
        {
            if (background) vm.RunInBackground(); else vm.RunV6FullOptimizeThroughSheet();
            ui.RunUntil(background ? vm.LastRunInBackgroundTask! : vm.LastRunOptimizeTask!);
            ui.RunUntil(vm.LastRunDoneTask!);
        });
        Assert.NotEmpty(vm.Ui.AgentRecord!.Steps);
        Assert.Equal("必須違反はありません", Assert.Single(notices).Lines[0]);
    }

    /// <summary>設定を変えて必須違反が無くなったら始めない（検査の終わりに、前の件数で判断しない）。</summary>
    [Fact]
    public async Task DoesNotStartWhenTheSettingChangeRemovedTheLastHardViolation()
    {
        var vm = NewVm();
        Wire(vm);
        vm.SetNeedDay(A, 0, "0", "");
        await vm.LastRefreshCheckTask!;
        Assert.Equal(0, vm.Ui.BestHard);
        Assert.True(vm.Ui.EngineRan);
        Assert.Null(vm.LastAgentTask);
    }

    [Fact]
    public async Task SameBoardIsNotRunTwice()
    {
        var vm = NewVm();
        vm.MaybeRunAgent();
        await vm.LastAgentTask!;
        vm.Undo();
        vm.Ui.BestHard = 1;
        var first = vm.LastAgentTask;
        vm.MaybeRunAgent();
        Assert.Same(first, vm.LastAgentTask);
    }
}
