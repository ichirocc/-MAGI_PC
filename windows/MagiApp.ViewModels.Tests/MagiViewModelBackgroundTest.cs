using MagiApp.ViewModels.Services;
using MagiApp.ViewModels.Tests.TestSupport;
using MagiApp.ViewModels.Work;
using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels.Tests;

/// <summary>
/// [Phase 10 本体] <see cref="MagiViewModel.RunInBackground"/>/<see cref="MagiViewModel.ApplyBgResult"/>
/// （<c>MagiViewModel.Background.cs</c>、Kotlin原本 <c>runInBackground()</c>/<c>applyBgResult()</c>/
/// <c>OptimizationWorker.doWork()</c> の移植）の検証。
///
/// <see cref="MagiViewModelOptimizeTest"/> と同じ規約に従う: <see cref="FakeOptimizationService"/>
/// を注入し実エンジンの探索を待たない。<c>[Collection("OptimizationRepositoryState")]</c>
/// （<see cref="Work.OptimizationRepository"/> はプロセス全体で共有される static——
/// <c>TestSupport/SerialCollections.cs</c> 参照）。
/// [2026-09-01] <c>RunInBackground</c> は当初開始時に同期的なファイルI/Oを行っていたため
/// <see cref="MagiViewModel.DataDir"/> の隔離が必須だったが、kill耐性の全撤去によりディスクI/Oは
/// 無くなった。<c>FreshTempDir</c> は自動保存（<c>AutoSave</c>）が触れる先を隔離する目的で維持する。
/// </summary>
[Collection("OptimizationRepositoryState")]
public class MagiViewModelBackgroundTest : IDisposable
{
    private readonly List<string> _dirs = new();

    public MagiViewModelBackgroundTest()
    {
        OptimizationRepository.SetRunning(false);
        OptimizationRepository.Clear();
    }

    public void Dispose()
    {
        OptimizationRepository.SetRunning(false);
        OptimizationRepository.Clear();
        foreach (var dir in _dirs)
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best-effort cleanup */ }
        }
    }

    /// <summary>止めた背景 Task の終了まで待つ。待たずに次のテストへ進むと、その後片付け
    /// （<c>OptimizationRepository.SetRunning(false)</c>）が次のテストの実行中フラグを下ろしてしまう。</summary>
    private static async Task StopAndDrain(MagiViewModel vm)
    {
        vm.Stop();
        try { await vm.LastRunInBackgroundTask!; } catch (OperationCanceledException) { }
    }

    private string FreshTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "magi-vm-bg-test-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        return dir;
    }

    private sealed class FakeOptimizationService : IOptimizationService
    {
        public int OptimizeCallCount { get; private set; }
        public Func<MagiState, int[][], V6FinalPort.ActionResult>? Result { get; set; }
        public Exception? ThrowInstead { get; set; }
        public bool HangUntilCancelled { get; set; }
        public ViolationReport? ProgressReport { get; set; }
        /// <summary>非 null なら、これが済むまで結果を返さない（途中経過が画面に届いてから終わらせる）。</summary>
        public TaskCompletionSource? Gate { get; set; }
        public bool RequestedSoftPolish { get; private set; }
        public V6Algorithm RequestedAlgorithm { get; private set; }

        public async Task<V6FinalPort.ActionResult> OptimizeAsync(
            MagiState state, int[][] schedule, int secondsRaw, int? workers, bool softPolish,
            V6Algorithm requestedAlgorithm, bool allowImpossible,
            Action<string, ViolationReport?, long, long>? onProgress, CancellationToken cancellationToken)
        {
            OptimizeCallCount++;
            RequestedSoftPolish = softPolish;
            RequestedAlgorithm = requestedAlgorithm;
            onProgress?.Invoke("テスト探索中", ProgressReport, 0, 0);
            if (HangUntilCancelled) await Task.Delay(Timeout.Infinite, cancellationToken);
            if (Gate is not null) await Gate.Task;
            if (ThrowInstead is not null) throw ThrowInstead;
            return Result!(state, schedule);
        }

        public Task<int[][]> SoftPolishAsync(MagiState state, int[][] schedule, int seconds, CancellationToken cancellationToken, Action<string>? onLine = null) =>
            throw new NotSupportedException("背景実行では使わない経路");
    }

    private static readonly IReadOnlyDictionary<string, string> EmptyS = new Dictionary<string, string>();
    private static readonly IReadOnlyDictionary<string, int> EmptyI = new Dictionary<string, int>();

    private static ViolationReport Report(int hard, int total) =>
        new(EmptyS, EmptyS, EmptyS, EmptyI, Total: total, Hard: hard, Soft: total, WeightedScore: total);

    private static V6FinalPort.ActionResult ActionResult(int hard, int total) => new(
        Schedule: MinimalState.BuildSchedule(),
        Report: Report(hard, total),
        Phase: "test:Fake",
        BusyDetail: new V6FinalPort.BusyDetail("Fake", "2名 x 7日", $"HARD {hard}件"),
        Logs: Array.Empty<MirrorLog>());

    [Fact]
    public void NoStateLoaded_DoesNotCallServiceAndStaysIdle()
    {
        var fake = new FakeOptimizationService();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir() };

        vm.RunInBackground();

        Assert.Equal(0, fake.OptimizeCallCount);
        Assert.False(vm.Ui.Running);
        Assert.Null(vm.LastRunInBackgroundTask);
    }

    [Fact]
    public void BlockedWhileAnotherBoardJobInFlight_DoesNotCallServiceAndNotifies()
    {
        var fake = new FakeOptimizationService();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.BeginBoardJob("読み込み");

        vm.RunInBackground();

        Assert.Equal(0, fake.OptimizeCallCount);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("実行中です", vm.Ui.Message);
    }

    [Fact]
    public async Task SecondCall_WhileFirstBackgroundRunInFlight_IsBlocked()
    {
        // [クラスKDoc「Kotlin原本との差①」検証] OptimizationRepository.SetRunning(true) を
        // RunInBackground() が同期的に立てるため、Task がまだ完了していなくても
        // 2回目の呼出しは RunBlockedByInFlight で弾かれるはず。
        var fake = new FakeOptimizationService { HangUntilCancelled = true };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunInBackground();
        Assert.NotNull(vm.LastRunInBackgroundTask);
        var firstTask = vm.LastRunInBackgroundTask;

        vm.RunInBackground();

        Assert.Same(firstTask, vm.LastRunInBackgroundTask); // 2回目は新しい Task を起動していない
        Assert.Equal(1, fake.OptimizeCallCount);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("実行中です", vm.Ui.Message);

        await StopAndDrain(vm);
    }

    [Fact]
    public async Task ImprovedResult_IsAdopted()
    {
        var fake = new FakeOptimizationService { Result = (_, _) => ActionResult(hard: 0, total: 0) };
        var st = MinimalState.Build();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = st, _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunInBackground();
        Assert.NotNull(vm.LastRunInBackgroundTask);
        await vm.LastRunInBackgroundTask!;

        Assert.Equal(1, fake.OptimizeCallCount);
        Assert.False(vm.Ui.Running);
        Assert.True(vm.Ui.HasResult);
        Assert.False(vm.Ui.MessageIsError);
        Assert.StartsWith("計算が完了しました（バックグラウンドで計算）。設定した必須条件を満たしています。", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("バックグラウンド最適化 完了"));
        Assert.False(OptimizationRepository.Running);
        // [3.694.0] 背景の開始行にも期間・人数・指紋、直後に設定の開始時。
        Assert.Matches("バックグラウンド最適化 開始 \\(予算[0-9]+s, 並列[0-9]+, 方式[A-Za-z0-9]+, 直す順番=重み（従来）\\) ・ 期間=2025-12-01〜2025-12-07（7日） ・ 職員=2名 ・ 状態指紋=[0-9a-f]{16} ・ 盤面指紋=[0-9a-f]{16}$",
            Assert.Single(vm.Ui.OpLog, l => l.Contains("バックグラウンド最適化 開始")));
        Assert.Single(vm.Ui.OpLog, l => l.Contains("設定の開始時: ネイティブ加速（設定）="));
    }

    /// <summary>[外部レビュー N6] 背景実行も前景と同じく画面の方式・仕上げ最適化で計算する。</summary>
    [Theory]
    [InlineData(true, V6Algorithm.Portfolio)]
    [InlineData(false, V6Algorithm.Alns)]
    public async Task UsesTheScreenAlgorithmAndSoftPolish(bool softPolish, V6Algorithm algorithm)
    {
        var fake = new FakeOptimizationService { Result = (_, _) => ActionResult(hard: 0, total: 0) };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.Ui.SoftPolish = softPolish;
        vm.Ui.V6Algorithm = algorithm;

        vm.RunInBackground();
        await vm.LastRunInBackgroundTask!;

        Assert.Equal(softPolish, fake.RequestedSoftPolish);
        Assert.Equal(algorithm, fake.RequestedAlgorithm);
    }

    /// <summary>[Android 3.509.4/3.510.3 同期] Kotlin原本 <c>runSummary = prev?.let { ... }</c>
    /// （背景完了は前景と違い <c>baseReport</c> 引数を渡さない4引数版 <c>ChangeSummary.of</c>）の移植検証。
    /// <c>prev</c> は開始時点の入力盤面（<c>_bgInput</c>）——ここでは <c>_currentSchedule</c>。</summary>
    [Fact]
    public async Task ImprovedResult_SetsRunSummaryReflectingScheduleChange()
    {
        var resultSchedule = new[] { new[] { 1, 0, 0, 0, 0, 0, 0 }, new[] { 0, 0, 0, 0, 0, 0, 0 } };
        var fake = new FakeOptimizationService { Result = (_, _) => new V6FinalPort.ActionResult(
            Schedule: resultSchedule,
            Report: Report(hard: 0, total: 0),
            Phase: "test:Fake",
            BusyDetail: new V6FinalPort.BusyDetail("Fake", "2名 x 7日", "HARD 0件"),
            Logs: Array.Empty<MirrorLog>()) };
        var st = MinimalState.Build();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = st, _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunInBackground();
        await vm.LastRunInBackgroundTask!;

        Assert.NotNull(vm.Ui.RunSummary);
        Assert.Equal(1, vm.Ui.RunSummary!.ChangedStaff);
        Assert.Equal(1, vm.Ui.RunSummary!.ChangedCells);
    }

    [Fact]
    public async Task WorseResult_KeepsPreviousResultAndDiscardsNewOne()
    {
        // [_resultSchedule は private] 直接注入できないため、まず1回目のバックグラウンド実行で
        // 良い結果(hard=0/total=0)を採用させて _resultSchedule を確立し、2回目の実行が
        // それより悪い結果(total=100)を返す状況を再現する——実運用の「再実行」と同じ経路。
        var fake = new FakeOptimizationService { Result = (_, _) => ActionResult(hard: 0, total: 0) };
        var st = MinimalState.Build();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = st, _currentSchedule = MinimalState.BuildSchedule() };
        vm.RunInBackground();
        await vm.LastRunInBackgroundTask!;
        Assert.True(vm.Ui.HasResult);

        fake.Result = (_, _) => ActionResult(hard: 0, total: 100);
        vm.RunInBackground();
        await vm.LastRunInBackgroundTask!;

        Assert.False(vm.Ui.Running);
        Assert.True(vm.Ui.HasResult);
        Assert.Contains("再作成の案は前より良くなかったので採用していません", vm.Ui.Message);
        Assert.True(vm.Ui.KeptPrevious);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("前回を維持"));
    }

    [Fact]
    public async Task Cancelled_ReportsStoppedAndReleasesRunningFlag()
    {
        var fake = new FakeOptimizationService { HangUntilCancelled = true };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunInBackground();
        Assert.True(vm.Ui.Running);
        Assert.True(OptimizationRepository.Running);

        vm.Stop();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.LastRunInBackgroundTask!);

        Assert.False(vm.Ui.Running);
        Assert.False(OptimizationRepository.Running);
        // [訂正: 旧コメントの前提は誤りだった] このテストは元々「Task.Delay(Timeout.Infinite, ct)を
        // Cancel()すると、その継続はStop()を呼んだスレッド上で同期的に走り切る」という前提で、
        // Stop()自身の一般文言("停止しました")より背景タスク側のより具体的な文言
        // ("バックグラウンド計算を停止しました")が必ず勝つと決め打ちしていた。実際には、await の
        // 継続はそのawaitが捕捉した SynchronizationContext 経由でスケジュールされる——実アプリの
        // UIスレッド用コンテキスト(DispatcherQueueSynchronizationContext)は継続を単一スレッドへ
        // 直列化するが、xUnitのAsyncTestSyncContextはスレッドプールへ非同期にポストするだけで
        // 直列化しない。そのため**この2つの書き手（Stop()の呼出元スレッドと背景タスクの継続）は
        // テスト実行時には実際に並行し得る**——間欠的な失敗（LinkedList走査中変更の例外／
        // メッセージが一般文言のまま、の両方）として実際に再現した。恒久対処として
        // LogOp をロックで保護した（MagiViewModel.cs 参照、走査中変更のクラッシュは解消済み）。
        // 一方「一般文言 vs 具体文言のどちらが最終値として残るか」は依然として2スレッド間の
        // 素の代入レース（Ui.Message はロック保護していない）で、実アプリでは単一UIスレッドの
        // 直列化により起きない前提のため、テスト側で人工的な同期を追加してまで固定しない。
        // 両文言に共通する部分文字列で検証し、どちらの順で書かれても意味のある主張
        // （「停止した」ことがメッセージ／ログの両方に残っている）だけを固定する。
        // 「対象」ラベリング自体の検証は Stop_WhileBackgroundRunningFlagSet_LogsBackgroundAsTarget で行う。
        Assert.Contains("停止しました", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("停止"));
    }

    [Fact]
    public void Stop_WhileBackgroundRunningFlagSet_LogsBackgroundAsTarget()
    {
        // [Stop() の「対象」ラベリング修正の検証] 背景実行には _boardJobLabel が無い
        // （MagiViewModel.Background.cs クラスKDoc参照）ため、OptimizationRepository.Running を
        // 見て「バックグラウンド最適化」と正しく名指しできることを、実タスクを介さず直接検証する
        // （MagiViewModelOptimizeTest.Stop_WhileRunningFlagSet_ResetsRunningAndLogsWhichJob と同じ手法）。
        var fake = new FakeOptimizationService();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        OptimizationRepository.SetRunning(true);
        vm.Ui.Running = true;

        vm.Stop();

        Assert.False(vm.Ui.Running);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("停止を押しました") && l.Contains("バックグラウンド最適化"));
    }

    [Fact]
    public async Task Failed_ReportsErrorAndReleasesRunningFlag()
    {
        var fake = new FakeOptimizationService { ThrowInstead = new InvalidOperationException("boom") };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunInBackground();
        await vm.LastRunInBackgroundTask!;

        Assert.False(vm.Ui.Running);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Equal("勤務表をつくれませんでした（内部エラー）。表示は始める前の勤務表です。もう一度お試しください（詳しくは設定＞詳細設定＞ログ）", vm.Ui.Message);
        Assert.False(OptimizationRepository.Running);
    }

    /// <summary>[Android 3.727.171] 結果なしで終わった（停止・失敗）なら、始める前の「つくった勤務表」の旗と、表示中の盤面の件数へ戻す（途中経過の件数を残さない）。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EndingWithoutAResultRestoresTheFlagAndTheCounts(bool cancel)
    {
        var fake = new FakeOptimizationService { Result = (_, _) => ActionResult(hard: 0, total: 0) };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.RunInBackground();
        await vm.LastRunInBackgroundTask!;
        Assert.True(vm.Ui.HasResult);
        var hard = vm.Ui.BestHard; var total = vm.Ui.TotalViolations;

        fake.ProgressReport = CovUReport(7);
        if (cancel) fake.HangUntilCancelled = true;
        else { fake.ThrowInstead = new InvalidOperationException("boom"); fake.Gate = new TaskCompletionSource(); }
        vm.RunInBackground();
        // xunit は Post を複数のスレッドで動かす＝途中経過が画面に届く前に終わらせると、数え直した件数のあとから上書きされる（アプリの UI スレッドは順番どおり）。
        Assert.True(await Task.Run(() => SpinWait.SpinUntil(() => vm.Ui.TotalViolations == 7, TimeSpan.FromSeconds(10))));
        fake.Gate?.SetResult();
        if (cancel)
        {
            Assert.False(vm.Ui.HasResult);
            vm.Stop();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.LastRunInBackgroundTask!);
        }
        else await vm.LastRunInBackgroundTask!;

        Assert.True(vm.Ui.HasResult);
        Assert.False(vm.Ui.Running);
        Assert.Equal(hard, vm.Ui.BestHard);
        Assert.Equal(total, vm.Ui.TotalViolations);
        if (!cancel) Assert.Contains("表示は始める前の勤務表です", vm.Ui.Message);
        // 実行の識別子も消える＝この後の違反チェックや取り込みの間を「作成中」と言わない（今月タブが診断の節を隠さない）。
        vm.Ui.Running = true;
        Assert.False(vm.BuildingNow());
    }

    /// <summary>始める前に勤務表が無ければ、結果なしで終わっても無いまま。</summary>
    [Fact]
    public async Task EndingWithoutAResultDoesNotClaimAResultThatWasNotThere()
    {
        var fake = new FakeOptimizationService { ThrowInstead = new InvalidOperationException("boom") };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunInBackground();
        await vm.LastRunInBackgroundTask!;

        Assert.False(vm.Ui.HasResult);
    }

    /// <summary>入力を維持したら、捨てた回とその前の回の回数固定の記録を、残した勤務表のものとして出さない。</summary>
    [Fact]
    public async Task KeptInputDropsTheOldPolishDiagnostics()
    {
        var fake = new FakeOptimizationService { Result = (_, _) => ActionResult(hard: 0, total: 100) };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.SetPolishDiagnostics(plateau: null, observedPinBlockedAttempts: 7, vm._currentSchedule!);

        vm.RunInBackground();
        await vm.LastRunInBackgroundTask!;

        Assert.True(vm.Ui.KeptPrevious);
        Assert.Equal(0, vm.Ui.ObservedPinBlockedAttempts);
    }

    /// <summary>始めた直後に、前の実行の経過時間を残さない（残すと、使い切った実行のあとは「仕上げ中」から始まる）。</summary>
    [Fact]
    public async Task StartingClearsTheElapsedTimeOfThePreviousRun()
    {
        var fake = new FakeOptimizationService { HangUntilCancelled = true };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.Ui.ElapsedMs = (vm.Ui.BudgetSec + 60) * 1000L;

        vm.RunInBackground();
        Assert.True(vm.Ui.ElapsedMs < vm.Ui.BudgetSec * 1000L, $"前の実行の経過が残っている: {vm.Ui.ElapsedMs}");

        await StopAndDrain(vm);
    }

    /// <summary>背景の結果にも、前景と同じ「ほかの案」が付く。</summary>
    [Fact]
    public async Task TheAdoptedResultBringsItsAlternatives()
    {
        var other = MinimalState.BuildSchedule();
        other[0][0] = 1;
        var fake = new FakeOptimizationService { Result = (_, _) => ActionResult(hard: 0, total: 0) with { Alternatives = new[] { other } } };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunInBackground();
        await vm.LastRunInBackgroundTask!;

        Assert.Single(vm.Ui.Alternatives);
        vm.ApplyAlternative(0);
        Assert.Equal(1, vm._currentSchedule![0][0]);
    }

    /// <summary>計算が終わったあと、反映の前に「やめる」を押したら、その結果は当てない。</summary>
    [Fact]
    public async Task StoppingAfterTheCalculationDiscardsTheResult()
    {
        MagiViewModel? vm = null;
        var made = MinimalState.BuildSchedule();
        made[0][0] = 1;
        var fake = new FakeOptimizationService { Result = (_, _) => { vm!.Stop(); return ActionResult(hard: 0, total: 0) with { Schedule = made }; } };
        vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.Ui.HasResult = true;

        vm.RunInBackground();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.LastRunInBackgroundTask!);

        Assert.Equal(0, vm._currentSchedule![0][0]);
        Assert.Equal("バックグラウンド最適化を停止しました", vm.Ui.Message);
        Assert.True(vm.Ui.HasResult);
        Assert.False(OptimizationRepository.Running);
    }

    /// <summary>採否の比べる基準は前景と同じ「個人の上限 0 のセルを外した入力」（生の入力と比べると、上限 0 のセルで人員を満たしていた盤面は毎回「前回を維持」になる）。</summary>
    [Fact]
    public async Task TheBaselineIsTheInputWithoutTheCellsOfAPersonalCapOfZero()
    {
        var st = MinimalState.Build(needDay1: new Dictionary<string, string> { ["1,0"] = "1" },
            staffRange: new Dictionary<string, MagiEngine.Model.Range> { ["0,1"] = new("", "0"), ["1,1"] = new("", "0") });
        var input = MinimalState.BuildSchedule();
        input[0][0] = 1;
        var made = MinimalState.BuildSchedule();
        var report = UnifiedViolationChecker.Check(st, made);
        Assert.Equal((0, 1), (UnifiedViolationChecker.Check(st, input).Hard, report.Hard));   // 生の入力のほうが必須は少ない
        var fake = new FakeOptimizationService { Result = (_, _) => ActionResult(hard: 0, total: 0) with { Schedule = made, Report = report } };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = st, _currentSchedule = input };

        vm.RunInBackground();
        await vm.LastRunInBackgroundTask!;

        Assert.False(vm.Ui.KeptPrevious);
        Assert.Equal(1, vm.Ui.BestHard);
    }

    /// <summary>[Android 3.727.171] 背景の結果にも、前景と同じ説明（終わり方・前との差・回数の固定が止めた手・所要のログ）を付ける。</summary>
    [Fact]
    public async Task TheAdoptedResultCarriesTheSameNotesAsAForegroundRun()
    {
        var stop = new V6FinalPort.StopSummary(true, V6FinalPort.StopKind.NormalStall, UsedSec: 84, BudgetSec: 120, StalledSec: 45, RemainingHard: 0);
        var time = new V6FinalPort.TimeSummary(84_000L, new[] { ("探索", 60_000L) }, Array.Empty<(string, long)>(), OverBudget: false);
        // 職員A の休は 7 回に固定、職員B の 1 日目は A の希望（始める前の盤面では満たせていない）
        var st = MinimalState.Build(staffRange: new Dictionary<string, MagiEngine.Model.Range> { ["0,0"] = new("7", "7") }, wishes: new Dictionary<string, int> { ["1,0"] = 1 });
        var before = MinimalState.BuildSchedule();
        var after = MinimalState.BuildSchedule();
        after[0][0] = 1;
        var blocks = new PinBlockAttribution();
        blocks.Record(ScheduleUtil.CachedProblem(st), before, after);
        var fake = new FakeOptimizationService { Result = (_, _) => ActionResult(hard: 0, total: 0) with { Stop = stop, Time = time, PinBlocks = blocks } };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = st, _currentSchedule = before };
        vm.Ui.DraftStage = true;

        vm.RunInBackground();
        await vm.LastRunInBackgroundTask!;

        Assert.False(vm.Ui.DraftStage);   // もう下書きではない（実行の名前を付けて押す）
        Assert.Equal(stop, vm.Ui.StopSummary);
        Assert.Equal(1, vm.Ui.ObservedPinBlockedAttempts);
        Assert.Equal((0, 0, 7, 1), vm.Ui.PinTargets.Select(t => (t.Staff, t.Shift, t.PinnedCount, t.Attempts)).Single());
        Assert.StartsWith("必須違反 1件 → 0件", vm.Ui.RunDelta);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("所要 84秒"));
    }

    // ===== ApplyBgResult の指紋ガード（[テスト可視性のためinternal化] を利用した単体検証） =====

    [Fact]
    public async Task ApplyBgResult_MismatchedRunId_IsDiscardedAsReplacedRun()
    {
        var fake = new FakeOptimizationService { HangUntilCancelled = true };
        var st = MinimalState.Build();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = st, _currentSchedule = MinimalState.BuildSchedule() };
        vm.RunInBackground(); // _bgRunId を確定させる（値は非公開のため直接比較しない）

        var bogus = new OptimizationRepository.BgResult(MinimalState.BuildSchedule(), Report(0, 0), "test", RunId: -999L);
        await vm.ApplyBgResult(bogus);

        Assert.Contains(vm.Ui.OpLog, l => l.Contains("置き換えられた古い実行の結果"));
        // 破棄されたので HasResult は立たない（このテストでは他に結果を反映していない）。
        Assert.False(vm.Ui.HasResult);

        await StopAndDrain(vm);
    }

    [Fact]
    public async Task ApplyBgResult_StateChangedSinceStart_IsDiscardedWithMessage()
    {
        var fake = new FakeOptimizationService { HangUntilCancelled = true };
        var st = MinimalState.Build();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = st, _currentSchedule = MinimalState.BuildSchedule() };
        vm.RunInBackground();
        // 実行中に入力が変わった状況を模擬(職員名を変える等ではなく、単純に別の State に差し替える)。
        vm._state = MinimalState.Build(startDate: "2025-12-08", endDate: "2025-12-14");

        var stale = new OptimizationRepository.BgResult(MinimalState.BuildSchedule(), Report(0, 0), "test", RunId: 0L);
        await vm.ApplyBgResult(stale);

        Assert.Contains("結果は反映しませんでした", vm.Ui.Message);
        Assert.True(vm.Ui.MessageIsError);   // 捨てた＝失敗の色
        Assert.False(vm.Ui.Running);
        Assert.False(vm.Ui.HasResult);

        await StopAndDrain(vm);
    }

    /// <summary>[Android 3.727.171] 捨てたときも、始める前に勤務表があったなら旗を戻す。</summary>
    [Fact]
    public async Task ApplyBgResult_DiscardedForChangedInput_RestoresTheFlag()
    {
        var fake = new FakeOptimizationService { HangUntilCancelled = true };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.Ui.HasResult = true;
        vm.RunInBackground();
        vm._state = MinimalState.Build(startDate: "2025-12-08", endDate: "2025-12-14");

        Assert.False(await vm.ApplyBgResult(new OptimizationRepository.BgResult(MinimalState.BuildSchedule(), Report(0, 0), "test", RunId: 0L)));

        Assert.True(vm.Ui.HasResult);

        await StopAndDrain(vm);
    }

    private static ViolationReport CovUReport(int hard) =>
        new(EmptyS, EmptyS, EmptyS, new Dictionary<string, int> { ["covU"] = hard }, Total: hard, Hard: hard, Soft: 0, WeightedScore: hard * 10000.0);

    /// <summary>[Android vm 取りこぼし] 背景の結果を採用したら、次回ヒントの族も採用した盤面から取る
    /// （旧: <c>_lastResultHard</c> だけ更新し、前の前景実行の族が残って別の族を名指ししていた）。</summary>
    [Fact]
    public async Task ApplyBgResult_AdoptedResultUpdatesTheHintFamily()
    {
        var vm = new MagiViewModel { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm._lastTopHardFamily = "禁止の並び（連勤など）";

        await vm.ApplyBgResult(new OptimizationRepository.BgResult(MinimalState.BuildSchedule(), CovUReport(2), "test", 0L));

        Assert.Equal(2, vm._lastResultHard);
        Assert.Equal("人員不足（必要人数）（2人）", vm._lastTopHardFamily);
    }

    /// <summary>維持の分岐も前景と同じ＝次回ヒントは維持した盤面（ここでは必須0）から取る。</summary>
    [Fact]
    public async Task ApplyBgResult_KeptInputUpdatesTheHintFromTheKeptBoard()
    {
        var fake = new FakeOptimizationService
        {
            Result = (_, _) => new V6FinalPort.ActionResult(MinimalState.BuildSchedule(), CovUReport(2), "test:Fake",
                new V6FinalPort.BusyDetail("Fake", "2名 x 7日", "HARD 2件"), Array.Empty<MirrorLog>()),
        };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm._lastResultHard = 5;
        vm._lastTopHardFamily = "人員不足（必要人数）";

        vm.RunInBackground();   // 入力（違反0）より悪い結果＝入力を維持する
        await vm.LastRunInBackgroundTask!;

        Assert.Contains("再作成の案は前より良くなかったので採用していません", vm.Ui.Message);
        Assert.True(vm.Ui.KeptPrevious);
        Assert.Equal(0, vm._lastResultHard);
        Assert.Null(vm._lastTopHardFamily);
    }

    /// <summary>[Android vm-2] 結果を反映した後の最後の処理で投げても「失敗しました」とは言わない
    /// （盤面は既に差し替え済み＝前景の §10 と同じく、今の勤務表で描き直す）。</summary>
    [Fact]
    public async Task FailureAfterAdoptingTheResultIsReportedAsALateErrorAndRedraws()
    {
        var fake = new FakeOptimizationService { Result = (_, _) => ActionResult(0, 0), ProgressReport = CovUReport(7), Gate = new TaskCompletionSource() };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.Ui.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UiState.Message) && vm.Ui.Message is { } m && m.StartsWith("計算が完了しました", StringComparison.Ordinal))
                throw new InvalidOperationException("late");
        };

        vm.RunInBackground();
        Assert.True(await Task.Run(() => SpinWait.SpinUntil(() => vm.Ui.TotalViolations == 7, TimeSpan.FromSeconds(10))));
        fake.Gate.SetResult();
        await vm.LastRunInBackgroundTask!;

        Assert.False(vm.Ui.Running);
        Assert.True(vm.Ui.HasResult);
        Assert.Equal((0L, 0), (vm.Ui.BestHard, vm.Ui.TotalViolations));   // 盤面だけでなく件数も今の勤務表のもの（Android 3.727.171）
        Assert.True(vm.Ui.MessageIsError);
        Assert.StartsWith("バックグラウンド最適化は終わりましたが", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("背景結果の反映に失敗"));
    }
}
