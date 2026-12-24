using MagiApp.ViewModels.Tests.TestSupport;
using MagiApp.ViewModels.Work;
using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels.Tests;

/// <summary>
/// [フェーズ9, Services/UseCases/DI層] <see cref="MagiViewModel.GenerateSmartInitial"/>
/// （<c>MagiViewModel.SmartInitial.cs</c>、Kotlin原本 <c>generateSmartInitial()</c> の移植）の検証。
///
/// <see cref="MagiViewModel.GenerateSmartInitial"/> は <see cref="MagiEngine.V6.V6FinalPort.HandleSmartInitial"/>
/// を <see cref="MagiApp.ViewModels.Services.IOptimizationService"/> 経由でなく直接呼ぶ
/// （<c>MagiViewModel.SmartInitial.cs</c> クラスKDoc参照）ため、<see cref="MagiViewModelOptimizeTest"/>
/// と異なりフェイク注入はできない——実エンジンをそのまま走らせる。初期解生成は探索を伴わない
/// 組立て処理（希望シフト→C1→必要人数→個人下限→残り埋め）のため実行は近似的に即時。
/// </summary>
[Collection("OptimizationRepositoryState")]
public class MagiViewModelSmartInitialTest
{
    public MagiViewModelSmartInitialTest()
    {
        OptimizationRepository.SetRunning(false);
        OptimizationRepository.Clear();
    }

    [Fact]
    public void NoStateLoaded_DoesNotStartAndStaysIdle()
    {
        var vm = new MagiViewModel();

        vm.GenerateSmartInitial();

        Assert.False(vm.Ui.Running);
        Assert.Null(vm.LastGenerateSmartInitialTask);
    }

    [Fact]
    public async Task GeneratesADraftAndMarksItAsResult()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.GenerateSmartInitial(confirmed: true);
        Assert.NotNull(vm.LastGenerateSmartInitialTask);
        await vm.LastGenerateSmartInitialTask!;

        Assert.False(vm.Ui.Running);
        Assert.True(vm.Ui.HasResult);
        Assert.False(vm.Ui.MessageIsError);
        Assert.Contains("下書きをつくりました", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("初期解生成 完了"));
        // [3.694.0] 開始行は 1 本・#N 付きで入力の期間・人数・指紋、完了行には生成した下書きの盤面指紋。
        var start = Assert.Single(vm.Ui.OpLog, l => l.Contains("初期解生成 開始"));
        Assert.Matches("#1 初期解生成 開始 ・ 期間=2025-12-01〜2025-12-07（7日） ・ 職員=2名 ・ 状態指紋=[0-9a-f]{16} ・ 盤面指紋=[0-9a-f]{16}$", start);
        Assert.Matches("#1 初期解生成 完了 必須=[0-9]+ 合計=[0-9]+ ・ 盤面指紋=[0-9a-f]{16}$", Assert.Single(vm.Ui.OpLog, l => l.Contains("初期解生成 完了")));
    }

    /// <summary>[Android 3.679.0] 盤面のある勤務表は確認してから置き換える（確認の文は今の必須違反を言う）。</summary>
    [Fact]
    public async Task AsksBeforeReplacingAnExistingBoard()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.GenerateSmartInitial();
        await vm.LastDraftPreviewTask!;   // [3.699.0] 確認の前に下書きを 1 回作る

        Assert.Null(vm.LastGenerateSmartInitialTask);
        Assert.Equal("今の勤務表を下書きで置き換えます。元に戻せます", vm.Ui.DraftConfirm);   // 結果が無い（数えていない）ときは件数を言わない（3.686.0）
        vm.DismissDraftConfirm();
        Assert.Null(vm.Ui.DraftConfirm);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("下書きで置き換えない（確認で取りやめ）"));   // 3.692.0
    }

    /// <summary>
    /// [3.271.0相当] 実行中ガード。他の実行（<see cref="MagiViewModel.RunV6FullOptimize"/> 等）と同じ
    /// <c>RunBlockedByInFlight</c> で断る（失敗の色・何が走っているかを名指し・押した痕跡を W で残す）。
    /// </summary>
    [Fact]
    public void BlockedWhileAnotherBoardJobInFlight_DoesNotRunAndLeavesScheduleUntouched()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.BeginBoardJob("読み込み"); // 別ジョブが進行中を模擬（EndBoardJobを呼ばず占有したまま）

        vm.GenerateSmartInitial(confirmed: true);

        Assert.Null(vm.LastGenerateSmartInitialTask);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Equal("読み込みの実行中です。終わるか「やめる」を押してから、もう一度お試しください。", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("[W]") && l.Contains("下書きづくり を取り消しました（読み込みが実行中）"));
        // 盤面は元の全休のまま——生成もPushUndoも一切走っていない。
        Assert.All(vm._currentSchedule!, row => Assert.All(row, cell => Assert.Equal(0, cell)));
    }

    /// <summary>[Android vm-3] 下書きで差し替えた後の診断が中止・失敗したら下書き前へ戻す（CSV 取込の 3.592.0 と同じ）。
    /// PushUndo が積んだ段も外す＝元に戻すの履歴は下書き前のまま。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RollsBackWhenTheDiagnosisStopsOrFailsAfterCommitting(bool cancel)
    {
        var st = MinimalState.Build();
        var sched = MinimalState.BuildSchedule();
        var vm = new MagiViewModel { _state = st, _currentSchedule = sched };
        vm.Ui.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(UiState.Message) || vm.Ui.Message is not { } m || !m.StartsWith("下書きをつくりました", StringComparison.Ordinal)) return;
            if (cancel) throw new OperationCanceledException();
            throw new InvalidOperationException("late");
        };

        vm.GenerateSmartInitial(confirmed: true);
        if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.LastGenerateSmartInitialTask!);
        else await vm.LastGenerateSmartInitialTask!;

        Assert.Same(st, vm._state);
        Assert.Equal(sched, vm._currentSchedule);
        Assert.Equal(0, vm.UndoStackCount);
        Assert.False(vm.Ui.CanUndo);
        Assert.Contains(cancel ? "停止" : "つくれませんでした", vm.Ui.Message);
    }

    /// <summary>作成の結果がある画面（段を積むと消える欄を入れておく）。</summary>
    private static MagiViewModel WithResultCards(MagiViewModel vm)
    {
        vm.Ui.HasResult = true; vm.Ui.EngineRan = true; vm.Ui.RunDelta = "必須違反 2件→0件"; vm.Ui.FixSearched = true;
        vm.Ui.RunSummary = new ChangeSummary(1, 2, 0, 0, true, new Dictionary<string, int>());
        vm.Ui.StopSummary = new V6FinalPort.StopSummary(true, V6FinalPort.StopKind.NormalStall, 10, 60, 5, 1);
        vm.Ui.BoundSummary = new V6FinalPort.BoundSummary(1, true, 100, 101.0, 0.01, false);
        return vm;
    }

    private static void AssertResultCardsKept(MagiViewModel vm)
    {
        Assert.True(vm.Ui.HasResult); Assert.True(vm.Ui.EngineRan); Assert.True(vm.Ui.FixSearched);
        Assert.Equal("必須違反 2件→0件", vm.Ui.RunDelta);
        Assert.NotNull(vm.Ui.RunSummary); Assert.NotNull(vm.Ui.StopSummary); Assert.NotNull(vm.Ui.BoundSummary);
    }

    private static void FailWhenShown(MagiViewModel vm) => vm.Ui.PropertyChanged += (_, e) =>
    {
        if (e.PropertyName == nameof(UiState.Message) && vm.Ui.Message is { } m && m.StartsWith("下書きをつくりました", StringComparison.Ordinal)) throw new InvalidOperationException("late");
    };

    /// <summary>[Android 3.727.168] 戻すときは、段を積んだときに消えたやり直しの段と結果のカードも戻す。</summary>
    [Fact]
    public async Task RollbackRestoresTheRedoStepAndTheResultCards()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.PushUndo(); vm.PushUndo(); vm.Undo();
        if (vm.LastRefreshCheckTask is { } t) await t;
        Assert.Equal((1, 1), (vm.UndoStackCount, vm.RedoStackCount));
        WithResultCards(vm);
        FailWhenShown(vm);

        vm.GenerateSmartInitial(confirmed: true);
        await vm.LastGenerateSmartInitialTask!;

        Assert.Equal((1, 1), (vm.UndoStackCount, vm.RedoStackCount));
        Assert.True(vm.Ui.CanUndo); Assert.True(vm.Ui.CanRedo);
        AssertResultCardsKept(vm);
    }

    /// <summary>[Android 3.727.168] 30 段いっぱいのときに積んで落ちた、いちばん古い段も戻す。</summary>
    [Fact]
    public async Task RollbackRestoresTheOldestStepDroppedByTheLimit()
    {
        var vm = new MagiViewModel { _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        for (var n = 0; n < 30; n++)
        {
            for (var b = 0; b < 5; b++) vm._currentSchedule![0][b] = (n >> b) & 1;   // 段ごとに違う盤面（最初の段は全部 休）
            vm.PushUndo();
        }
        FailWhenShown(vm);

        vm.GenerateSmartInitial(confirmed: true);
        await vm.LastGenerateSmartInitialTask!;

        Assert.Equal(30, vm.UndoStackCount);
        while (vm.UndoStackCount > 0) vm.Undo();
        Assert.All(vm._currentSchedule![0], c => Assert.Equal(0, c));   // いちばん古い段が、いちばん古い位置に戻っている
    }

    /// <summary>差し替えの前に止めても、空の段を残さず結果のカードを戻す（Kotlin <c>if (!done)</c>）。</summary>
    [Fact]
    public async Task StoppingBeforeTheSwapLeavesNoStepAndKeepsTheResultCards()
    {
        MagiViewModel? vm = null;
        var started = false;
        // 開始の記録のあと、下書きを作る前に設定の指紋を取るところで止める＝必ず差し替えの前（呼んだあとに Stop すると、たいてい差し替えのあとに効く）
        var cons2 = new WatchedList<C2Row>(() => { if (started) { started = false; vm!.Stop(); } });
        vm = WithResultCards(new MagiViewModel { _state = MinimalState.Build(cons2: cons2), _currentSchedule = MinimalState.BuildSchedule() });
        vm.Ui.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(UiState.OpLog) && vm.Ui.OpLog[0].Contains("初期解生成 開始")) started = true; };

        vm.GenerateSmartInitial(confirmed: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.LastGenerateSmartInitialTask!);

        Assert.Equal(0, vm.UndoStackCount);
        Assert.False(vm.Ui.CanUndo);
        AssertResultCardsKept(vm);
    }

    /// <summary>中身は空。読まれたら知らせる。</summary>
    private sealed class WatchedList<T>(Action onRead) : IReadOnlyList<T>
    {
        public int Count { get { onRead(); return 0; } }
        public T this[int index] => throw new ArgumentOutOfRangeException(nameof(index));
        public IEnumerator<T> GetEnumerator() { onRead(); return Enumerable.Empty<T>().GetEnumerator(); }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
