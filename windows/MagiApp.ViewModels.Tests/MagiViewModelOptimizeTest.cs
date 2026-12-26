using MagiApp.ViewModels.Services;
using MagiApp.ViewModels.Tests.TestSupport;
using MagiApp.ViewModels.Work;
using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels.Tests;

/// <summary>
/// [フェーズ9, Services/UseCases/DI層] <see cref="MagiViewModel.RunV6FullOptimize"/>
/// （<c>MagiViewModel.Optimize.cs</c>、Kotlin原本 <c>runV6FullOptimize()</c> の移植）の検証。
///
/// <see cref="FakeOptimizationService"/> を <see cref="MagiViewModel(IOptimizationService)"/> 経由で
/// 注入し、実エンジン（数百ms〜数百秒の探索）を待たずに、呼出しの間接化・keep-best判定
/// （入力が結果より良ければ入力を維持）・停止時の直前盤面保持・失敗時のメッセージだけを検証する。
///
/// [Phase 10 以降] <see cref="MagiViewModel.RunV6FullOptimize"/>/<see cref="MagiViewModel.RunSoftPolish"/>/
/// <see cref="MagiViewModel.Stop"/> は実行中マーカーの読み書き（<c>MagiViewModel.RunMarker.cs</c>）を
/// 伴うため、各テストは <see cref="FreshTempDir"/> で隔離した一時ディレクトリを
/// <see cref="MagiViewModel.DataDir"/> へ注入する（既定の <c>LocalApplicationData</c> は触らない＝
/// <see cref="MagiViewModelPersistenceTest"/> と同じ規約）。
/// </summary>
[Collection("OptimizationRepositoryState")]
public class MagiViewModelOptimizeTest : IDisposable
{
    private readonly List<string> _dirs = new();

    public MagiViewModelOptimizeTest()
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

    private string FreshTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "magi-vm-optimize-test-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        _dirs.Add(dir);
        return dir;
    }

    private sealed class FakeOptimizationService : IOptimizationService
    {
        public int OptimizeCallCount { get; private set; }
        public Func<MagiState, int[][], V6FinalPort.ActionResult>? Result { get; set; }
        public Exception? ThrowInstead { get; set; }

        /// <summary>true にすると、呼出元がキャンセルするまで完了しない（Stop()検証用）。</summary>
        public bool HangUntilCancelled { get; set; }

        public async Task<V6FinalPort.ActionResult> OptimizeAsync(
            MagiState state, int[][] schedule, int secondsRaw, int? workers, bool softPolish,
            V6Algorithm requestedAlgorithm, bool allowImpossible,
            Action<string, ViolationReport?, long, long>? onProgress, CancellationToken cancellationToken)
        {
            OptimizeCallCount++;
            onProgress?.Invoke("テスト探索中", null, 0, 0);
            if (HangUntilCancelled)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            if (ThrowInstead is not null) throw ThrowInstead;
            return Result!(state, schedule);
        }

        public bool? LastExtraRefineRequirePostHardDrop { get; private set; }
        public WishFloorMode? LastWishFloorMode { get; private set; }

        public Task<V6FinalPort.ActionResult> OptimizeWithFlagsAsync(
            MagiState state, int[][] schedule, int secondsRaw, int? workers, bool softPolish,
            V6Algorithm requestedAlgorithm, bool allowImpossible, bool extraRefineRequirePostHardDrop, WishFloorMode wishFloorMode,
            Action<string, ViolationReport?, long, long>? onProgress, CancellationToken cancellationToken)
        {
            LastExtraRefineRequirePostHardDrop = extraRefineRequirePostHardDrop;
            LastWishFloorMode = wishFloorMode;
            return OptimizeAsync(state, schedule, secondsRaw, workers, softPolish, requestedAlgorithm, allowImpossible, onProgress, cancellationToken);
        }

        public int SoftPolishCallCount { get; private set; }
        public Func<MagiState, int[][], int[][]>? PolishedSchedule { get; set; }
        public Exception? ThrowInsteadOnSoftPolish { get; set; }

        public Task<int[][]> SoftPolishAsync(MagiState state, int[][] schedule, int seconds, CancellationToken cancellationToken, Action<string>? onLine = null)
        {
            SoftPolishCallCount++;
            if (ThrowInsteadOnSoftPolish is not null) throw ThrowInsteadOnSoftPolish;
            return Task.FromResult(PolishedSchedule?.Invoke(state, schedule) ?? schedule);
        }
    }

    private static readonly IReadOnlyDictionary<string, string> EmptyS = new Dictionary<string, string>();
    private static readonly IReadOnlyDictionary<string, int> EmptyI = new Dictionary<string, int>();

    private static ViolationReport Report(int hard, int total) =>
        new(EmptyS, EmptyS, EmptyS, EmptyI, Total: total, Hard: hard, Soft: total, WeightedScore: total);

    [Fact]
    public void NoStateLoaded_DoesNotCallServiceAndStaysIdle()
    {
        var fake = new FakeOptimizationService();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir() };

        vm.RunV6FullOptimizeThroughSheet();

        Assert.Equal(0, fake.OptimizeCallCount);
        Assert.False(vm.Ui.Running);
        Assert.Null(vm.LastRunOptimizeTask);
    }

    [Fact]
    public void BlockedWhileAnotherBoardJobInFlight_DoesNotCallServiceAndNotifies()
    {
        var fake = new FakeOptimizationService();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.BeginBoardJob("読み込み"); // 別ジョブが進行中を模擬（EndBoardJobを呼ばず占有したまま）

        vm.RunV6FullOptimizeThroughSheet();

        Assert.Equal(0, fake.OptimizeCallCount);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("実行中です", vm.Ui.Message);
    }

    [Fact]
    public async Task ImprovedResult_IsAdoptedAndMarkedAsResult()
    {
        var fake = new FakeOptimizationService
        {
            Result = (state, _) => new V6FinalPort.ActionResult(
                Schedule: MinimalState.BuildSchedule(),
                Report: Report(hard: 0, total: 0),
                Phase: "test:Fake",
                BusyDetail: new V6FinalPort.BusyDetail("Fake", "2名 x 7日", "HARD 0件"),
                Logs: Array.Empty<MirrorLog>()),
        };
        var st = MinimalState.Build();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = st, _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunV6FullOptimizeThroughSheet();
        Assert.NotNull(vm.LastRunOptimizeTask);
        await vm.LastRunOptimizeTask!;

        Assert.Equal(1, fake.OptimizeCallCount);
        Assert.False(vm.Ui.Running);
        Assert.True(vm.Ui.HasResult);
        Assert.False(vm.Ui.MessageIsError);
        Assert.Contains("計算が完了しました", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("最適化 完了"));
    }

    private (MagiViewModel Vm, List<RunDoneNotice> Notices) VmWithNotices(FakeOptimizationService fake)
    {
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        var notices = new List<RunDoneNotice>();
        vm.RunFinished += n => { Assert.False(vm.Ui.Running); notices.Add(n); };
        return (vm, notices);
    }

    private static FakeOptimizationService FakeReturning(int hard, int total) => new()
    {
        Result = (_, _) => new V6FinalPort.ActionResult(
            Schedule: MinimalState.BuildSchedule(), Report: Report(hard, total), Phase: "test:Fake",
            BusyDetail: new V6FinalPort.BusyDetail("Fake", "2名 x 7日", ""), Logs: Array.Empty<MirrorLog>()),
    };

    [Fact]
    public async Task FinishedRun_AnnouncesOnceAfterRunningIsCleared()
    {
        var (vm, notices) = VmWithNotices(FakeReturning(0, 0));
        vm.RunV6FullOptimizeThroughSheet();
        await vm.LastRunOptimizeTask!;
        await vm.LastRunDoneTask!;
        var n = Assert.Single(notices);
        Assert.Equal(CompletedText.NotifyDoneTitle, n.Title);
        Assert.Equal("必須違反はありません", n.Lines[0]);
    }

    [Fact]
    public async Task RunThatKeepsThePreviousSchedule_SaysSo()
    {
        var (vm, notices) = VmWithNotices(FakeReturning(9, 99));
        vm.RunV6FullOptimizeThroughSheet();
        await vm.LastRunOptimizeTask!;
        await vm.LastRunDoneTask!;
        Assert.Equal(CompletedText.NotifyKeptTitle, Assert.Single(notices).Title);
    }

    [Fact]
    public async Task FailedRun_AnnouncesTheReasonWithoutTheExceptionName()
    {
        var (vm, notices) = VmWithNotices(new FakeOptimizationService { ThrowInstead = new InvalidOperationException("boom") });
        vm.RunV6FullOptimizeThroughSheet();
        await vm.LastRunOptimizeTask!;
        await vm.LastRunDoneTask!;
        var n = Assert.Single(notices);
        Assert.Equal(CompletedText.NotifyFailedTitle, n.Title);
        Assert.DoesNotContain("boom", string.Concat(n.Lines));
    }

    [Fact]
    public async Task StoppedRun_AnnouncesNothing()
    {
        var (vm, notices) = VmWithNotices(new FakeOptimizationService { HangUntilCancelled = true });
        vm.RunV6FullOptimizeThroughSheet();
        vm.Stop();
        try { await vm.LastRunOptimizeTask!; } catch (OperationCanceledException) { }
        Assert.Null(vm.LastRunDoneTask);
        Assert.Empty(notices);
    }

    [Fact]
    public async Task FinishedBackgroundRun_AnnouncesOnce()
    {
        var (vm, notices) = VmWithNotices(FakeReturning(0, 0));
        vm.RunInBackground();
        await vm.LastRunInBackgroundTask!;
        await vm.LastRunDoneTask!;
        Assert.Equal(CompletedText.NotifyDoneTitle, Assert.Single(notices).Title);
    }

    /// <summary>[Android 3.509.4/3.510.3 同期] 完了カード用の前後比較 <c>ChangeSummary</c> が入力/結果盤面の
    /// 差から正しく作られ、<c>Ui.RunSummary</c> へ反映されることを検証する。</summary>
    [Fact]
    public async Task ImprovedResult_SetsRunSummaryReflectingScheduleChange()
    {
        var resultSchedule = new[] { new[] { 1, 0, 0, 0, 0, 0, 0 }, new[] { 0, 0, 0, 0, 0, 0, 0 } };
        var fake = new FakeOptimizationService
        {
            Result = (state, _) => new V6FinalPort.ActionResult(
                Schedule: resultSchedule,
                Report: Report(hard: 0, total: 0),
                Phase: "test:Fake",
                BusyDetail: new V6FinalPort.BusyDetail("Fake", "2名 x 7日", "HARD 0件"),
                Logs: Array.Empty<MirrorLog>()),
        };
        var st = MinimalState.Build();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = st, _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunV6FullOptimizeThroughSheet();
        await vm.LastRunOptimizeTask!;

        Assert.NotNull(vm.Ui.RunSummary);
        Assert.Equal(1, vm.Ui.RunSummary!.ChangedStaff);
        Assert.Equal(1, vm.Ui.RunSummary!.ChangedCells);
    }

    /// <summary>[Android 3.727.170] 回数の固定が止めた手は結果の <c>PinBlocks</c>（後処理＋上限 0 の日の救済）から出す＝後処理の盤面を採らなかった回でも出る。</summary>
    [Fact]
    public async Task AdoptedResult_ShowsThePinBlocksOfTheResultEvenWithoutThePostRecord()
    {
        var st = MinimalState.Build(staffRange: new Dictionary<string, MagiEngine.Model.Range> { ["0,0"] = new("7", "7") });
        var moved = MinimalState.BuildSchedule();
        moved[0][0] = 1;
        var blocks = new PinBlockAttribution();
        blocks.Record(ScheduleUtil.CachedProblem(st), MinimalState.BuildSchedule(), moved);
        var fake = new FakeOptimizationService
        {
            Result = (_, _) => new V6FinalPort.ActionResult(
                Schedule: MinimalState.BuildSchedule(), Report: Report(hard: 0, total: 0), Phase: "test:Fake",
                BusyDetail: new V6FinalPort.BusyDetail("Fake", "2名 x 7日", "HARD 0件"), Logs: Array.Empty<MirrorLog>(), PinBlocks: blocks),
        };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = st, _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunV6FullOptimizeThroughSheet();
        await vm.LastRunOptimizeTask!;

        Assert.Equal(1, vm.Ui.ObservedPinBlockedAttempts);
        Assert.Equal((0, 0, 7, 1), vm.Ui.PinTargets.Select(t => (t.Staff, t.Shift, t.PinnedCount, t.Attempts)).Single());
    }

    [Fact]
    public async Task ForegroundRun_PassesExtraRefineOffAndWishFloorOff()
    {
        var fake = new FakeOptimizationService
        {
            Result = (state, schedule) => new V6FinalPort.ActionResult(
                Schedule: schedule,
                Report: Report(hard: 0, total: 0),
                Phase: "test:Fake",
                BusyDetail: new V6FinalPort.BusyDetail("Fake", "2名 x 7日", "HARD 0件"),
                Logs: Array.Empty<MirrorLog>()),
        };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        try
        {
            vm.SetSearchStrength(SearchStrength.Thorough);
            vm.RunV6FullOptimizeThroughSheet();
            await vm.LastRunOptimizeTask!;
            Assert.False(fake.LastExtraRefineRequirePostHardDrop);
            Assert.Equal(WishFloorMode.Off, fake.LastWishFloorMode);
        }
        finally
        {
            SearchStrength.Normal.Apply();
        }
    }

    // ===== [3.694.0] 開始行（#N・期間・職員・指紋）、設定の開始時、完了行の盤面指紋 =====

    [Fact]
    public async Task StartLineCarriesTheRunNumberPeriodStaffAndFingerprintsAndTheSettingsSnapshotFollows()
    {
        var fake = new FakeOptimizationService
        {
            Result = (state, schedule) => new V6FinalPort.ActionResult(
                Schedule: schedule, Report: Report(hard: 0, total: 0), Phase: "test:Fake",
                BusyDetail: new V6FinalPort.BusyDetail("Fake", "2名 x 7日", "HARD 0件"), Logs: Array.Empty<MirrorLog>()),
        };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunV6FullOptimizeThroughSheet();
        await vm.LastRunOptimizeTask!;

        var start = Assert.Single(vm.Ui.OpLog, l => l.Contains("最適化 開始 (予算"));
        Assert.Contains("#1 最適化 開始 (予算", start);
        Assert.Matches(" ・ 期間=2025-12-01〜2025-12-07（7日） ・ 職員=2名 ・ 状態指紋=[0-9a-f]{16} ・ 盤面指紋=[0-9a-f]{16}$", start);
        var settings = Assert.Single(vm.Ui.OpLog, l => l.Contains("設定の開始時: "));
        Assert.Contains("#1 設定の開始時: ネイティブ加速（設定）=", settings);
        Assert.Contains(" / Kotlin照合（設定）=", settings);
        Assert.Contains(" / 一括見直しの自動調整=ON / 公平化/適切回数の他ソフト許容(6%)=", settings);
        Assert.EndsWith(" / 回数連鎖研磨=" + (PolishGate.CountChainPolish ? "ON" : "OFF"), settings);
        // 設定の行は開始行の直後（新しい順なので index が 1 小さい）。
        var list = vm.Ui.OpLog.ToList();
        Assert.Equal(list.IndexOf(start) - 1, list.IndexOf(settings));
        var done = Assert.Single(vm.Ui.OpLog, l => l.Contains("最適化 完了 必須=0 合計=0 重み=0（重み（従来）） (test:Fake)"));
        Assert.Matches(" ・ 盤面指紋=[0-9a-f]{16}$", done);
    }

    [Fact]
    public async Task SettingsSnapshotIsLoggedOnceWhileUnchanged()
    {
        var fake = new FakeOptimizationService
        {
            Result = (state, schedule) => new V6FinalPort.ActionResult(
                Schedule: schedule, Report: Report(hard: 0, total: 0), Phase: "test:Fake",
                BusyDetail: new V6FinalPort.BusyDetail("Fake", "2名 x 7日", "HARD 0件"), Logs: Array.Empty<MirrorLog>()),
        };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunV6FullOptimizeThroughSheet();
        await vm.LastRunOptimizeTask!;
        vm.RunV6FullOptimizeThroughSheet();
        await vm.LastRunOptimizeTask!;

        Assert.Equal(2, vm.Ui.OpLog.Count(l => l.Contains("最適化 開始 (予算")));
        Assert.Contains("#1 設定の開始時: ", Assert.Single(vm.Ui.OpLog, l => l.Contains("設定の開始時: ")));
    }

    [Fact]
    public async Task SettingsSnapshotRemainsWhenTheRunFails()
    {
        var fake = new FakeOptimizationService { ThrowInstead = new InvalidOperationException("boom") };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunV6FullOptimizeThroughSheet();
        await vm.LastRunOptimizeTask!;

        Assert.Single(vm.Ui.OpLog, l => l.Contains("#1 設定の開始時: "));
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("最適化 失敗"));
    }

    [Fact]
    public async Task WorseResult_KeepsInputScheduleAndSaysSoInMessage()
    {
        var fake = new FakeOptimizationService
        {
            // 入力(全休・違反0)より明確に悪い結果（Hard=0/Total=100）を返す＝keep-bestが入力を維持するはず。
            Result = (state, _) => new V6FinalPort.ActionResult(
                Schedule: MinimalState.BuildSchedule(),
                Report: Report(hard: 0, total: 100),
                Phase: "test:Fake",
                BusyDetail: new V6FinalPort.BusyDetail("Fake", "2名 x 7日", "HARD 0件"),
                Logs: Array.Empty<MirrorLog>()),
        };
        var st = MinimalState.Build();
        var inputSchedule = MinimalState.BuildSchedule();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = st, _currentSchedule = inputSchedule };

        vm.RunV6FullOptimizeThroughSheet();
        await vm.LastRunOptimizeTask!;

        Assert.False(vm.Ui.Running);
        Assert.True(vm.Ui.HasResult);
        Assert.False(vm.Ui.MessageIsError);
        Assert.Contains("再作成の案は前より良くなかったので採用していません", vm.Ui.Message);
        Assert.True(vm.Ui.KeptPrevious);
        // 採用された盤面は入力(全休)のまま——結果側の盤面ではない。
        Assert.All(vm.Ui.Schedule, row => Assert.All(row, cell => Assert.Equal(0, cell)));
    }

    [Fact]
    public async Task WorseResult_WithCapZeroHardRise_AppendsReasonToMessage()
    {
        var fake = new FakeOptimizationService
        {
            Result = (state, _) => new V6FinalPort.ActionResult(
                Schedule: MinimalState.BuildSchedule(),
                Report: Report(hard: 0, total: 100),
                Phase: "test:Fake",
                BusyDetail: new V6FinalPort.BusyDetail("Fake", "2名 x 7日", "HARD 0件"),
                Logs: Array.Empty<MirrorLog>(),
                CapZero: new V6FinalPort.CapZeroNotice(3, 0, 2)),
        };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunV6FullOptimizeThroughSheet();
        await vm.LastRunOptimizeTask!;

        Assert.StartsWith("再作成の案は前より良くなかったので採用していません（", vm.Ui.Message);
        Assert.EndsWith("勤務表はそのままです。 今の勤務表には個人の上限0のシフトが3件入っています（だれのどの日かは今月タブの『設定の見直し』に出ます）。最適化は上限0の勤務を置かないため、必須0件まで戻らないことがあります。条件タブの『年間マスター』の『③ 回数（1人あたり）』で上限を見直すか、このまま使えます", vm.Ui.Message);
    }

    /// <summary>結果を反映したあと、「ほかの案」を調べている間に「やめる」を押した回も、言うとおり前の勤務表へ戻す。</summary>
    [Fact]
    public async Task StoppingWhileTheAlternativesAreCheckedKeepsTheInput()
    {
        var made = MinimalState.BuildSchedule();
        made[0][0] = 1;
        var fake = new FakeOptimizationService
        {
            Result = (_, _) => new V6FinalPort.ActionResult(
                Schedule: made, Report: Report(0, 0), Phase: "test:Fake", BusyDetail: new V6FinalPort.BusyDetail("Fake", "2名 x 7日", "HARD 0件"),
                Logs: Array.Empty<MirrorLog>(), Alternatives: new[] { MinimalState.BuildSchedule() }),
        };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        var stopped = false;
        vm.Ui.PropertyChanged += (_, e) =>
        {
            if (!stopped && e.PropertyName == nameof(UiState.OpLog) && vm.Ui.OpLog.Any(l => l.Contains("最適化 完了"))) { stopped = true; vm.Stop(); }
        };

        vm.RunV6FullOptimizeThroughSheet();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.LastRunOptimizeTask!);

        Assert.True(stopped);
        Assert.Equal(0, vm._currentSchedule![0][0]);
        Assert.StartsWith("停止しました。直前の勤務表（", vm.Ui.Message);
        Assert.Empty(vm.Ui.Alternatives);
    }

    [Fact]
    public async Task CancelledRun_KeepsInputScheduleAndReportsStopped()
    {
        var fake = new FakeOptimizationService { ThrowInstead = new OperationCanceledException() };
        var st = MinimalState.Build();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = st, _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunV6FullOptimizeThroughSheet();
        Assert.NotNull(vm.LastRunOptimizeTask);
        // Kotlin原本の runV6FullOptimize は停止処理(keep-best保持・ログ)のあと `throw e` で
        // CancellationException を再送出する（呼出元は viewModelScope の fire-and-forget で誰も
        // 観測しない）。この移植の Task も同じ理由で Canceled 状態のまま終わる
        // （確立済みの規約: MagiViewModelPersistenceTest の同型アサーション参照）。
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.LastRunOptimizeTask!);

        Assert.False(vm.Ui.Running);
        Assert.False(vm.Ui.HasResult);   // 実行前に結果なし→停止しても結果なし
        Assert.False(vm.Ui.MessageIsError);
        Assert.Contains("停止しました", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("停止: 直前の勤務表"));
    }

    [Fact]
    public async Task FailedRun_ReportsErrorAndDoesNotCrash()
    {
        var fake = new FakeOptimizationService { ThrowInstead = new InvalidOperationException("boom") };
        var st = MinimalState.Build();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = st, _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunV6FullOptimizeThroughSheet();
        await vm.LastRunOptimizeTask!;

        Assert.False(vm.Ui.Running);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("つくれませんでした", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("最適化 失敗"));
    }

    [Fact]
    public void RunBlockedByInFlightMessage_NamesTheRunningJob()
    {
        var fake = new FakeOptimizationService();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.BeginBoardJob("読み込み");

        vm.RunV6FullOptimizeThroughSheet();

        Assert.Contains("読み込み", vm.Ui.Message);
    }

    // ===== RunSoftPolish（MagiViewModel.Optimize.cs, Kotlin原本 runSoftPolish 1411-1504行）=====

    [Fact]
    public async Task SoftPolish_NoGain_ReportsNoFurtherImprovement()
    {
        // MinimalState.Build() は制約皆無＝どの盤面も違反0。gain=0 の「要調整は減りませんでした」分岐を検証。
        var fake = new FakeOptimizationService();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunSoftPolish();
        Assert.NotNull(vm.LastRunSoftPolishTask);
        await vm.LastRunSoftPolishTask!;

        Assert.Equal(1, fake.SoftPolishCallCount);
        Assert.False(vm.Ui.Running);
        Assert.True(vm.Ui.HasResult);
        Assert.False(vm.Ui.MessageIsError);
        Assert.Contains("要調整は減りませんでした", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("ソフト研磨 完了"));
    }

    /// <summary>[Android 3.475.0] 重みが良くなれば件数の合計が増えても採る。採った回に「勤務表は変えていません」と言わない。</summary>
    [Fact]
    public async Task SoftPolish_AdoptedBoardWithMoreViolationsIsNotCalledUnchanged()
    {
        var st = MinimalState.Build(staffRange: new Dictionary<string, MagiEngine.Model.Range> { ["1,1"] = new("2", "3") });
        var before = MinimalState.BuildSchedule();
        var after = MinimalState.BuildSchedule();
        after[1][0] = 1; after[1][3] = 1;
        var (rb, ra) = (UnifiedViolationChecker.Check(st, before), UnifiedViolationChecker.Check(st, after));
        Assert.True(ra.WeightedScore < rb.WeightedScore && ra.Total > rb.Total, $"{rb.Total}→{ra.Total} {rb.WeightedScore}→{ra.WeightedScore}");
        var vm = new MagiViewModel(new FakeOptimizationService { PolishedSchedule = (_, _) => after }) { DataDir = FreshTempDir(), _state = st, _currentSchedule = before };

        vm.RunSoftPolish();
        await vm.LastRunSoftPolishTask!;

        Assert.Equal(1, vm._currentSchedule![1][0]);
        Assert.StartsWith("自動で整えました。", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains($"（採用: 合計+{ra.Total - rb.Total}・重み{(int)rb.WeightedScore}→{(int)ra.WeightedScore}）"));
    }

    /// <summary>[Android 3.509.4/3.510.3 同期] ソフト研磨完了時も <c>Ui.RunSummary</c> が設定される。keep-best は
    /// 実エンジンで再検査するため、フィクスチャは入力と同点（総合4件）になる2職員間スワップを使う
    /// （単純な1セル追加は fair/weekly/apt の偏差で入力より悪化し、0セルのまま検証にならない）。</summary>
    [Fact]
    public async Task SoftPolish_SetsRunSummaryReflectingScheduleChange()
    {
        var input = new[] { new[] { 1, 0, 0, 0, 0, 0, 0 }, new[] { 0, 1, 0, 0, 0, 0, 0 } };
        var polished = new[] { new[] { 0, 1, 0, 0, 0, 0, 0 }, new[] { 1, 0, 0, 0, 0, 0, 0 } };
        var fake = new FakeOptimizationService { PolishedSchedule = (_, _) => polished };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = input };

        vm.RunSoftPolish();
        await vm.LastRunSoftPolishTask!;

        Assert.NotNull(vm.Ui.RunSummary);
        Assert.Equal(2, vm.Ui.RunSummary!.ChangedStaff);
        Assert.Equal(4, vm.Ui.RunSummary!.ChangedCells);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SoftPolish_Cancelled_KeepsInputAndReportsStopped(bool hadResult)
    {
        var fake = new FakeOptimizationService { ThrowInsteadOnSoftPolish = new OperationCanceledException() };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.Ui.HasResult = hadResult;

        vm.RunSoftPolish();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.LastRunSoftPolishTask!);

        Assert.False(vm.Ui.Running);
        Assert.Equal(hadResult, vm.Ui.HasResult);
        Assert.Contains("停止しました", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("ソフト研磨 停止: 直前の勤務表"));
    }

    [Fact]
    public async Task SoftPolish_Failure_ReportsErrorAndDoesNotCrash()
    {
        var fake = new FakeOptimizationService { ThrowInsteadOnSoftPolish = new InvalidOperationException("boom") };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunSoftPolish();
        await vm.LastRunSoftPolishTask!;

        Assert.False(vm.Ui.Running);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("整えられませんでした", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("ソフト研磨 失敗"));
    }

    [Fact]
    public void SoftPolish_BlockedWhileAnotherJobInFlight_DoesNotCallService()
    {
        var fake = new FakeOptimizationService();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.BeginBoardJob("勤務表づくり");

        vm.RunSoftPolish();

        Assert.Equal(0, fake.SoftPolishCallCount);
        Assert.True(vm.Ui.MessageIsError);
    }

    // ===== Stop（MagiViewModel.Optimize.cs, Kotlin原本 stop() 1506-1544行）=====

    [Fact]
    public void Stop_WithNothingRunning_IsANoOp()
    {
        var fake = new FakeOptimizationService();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.Stop(); // 例外を投げないこと。

        Assert.False(vm.Ui.Running);
    }

    [Fact]
    public async Task Stop_CancelsInFlightOptimizeRun()
    {
        var fake = new FakeOptimizationService { HangUntilCancelled = true };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunV6FullOptimizeThroughSheet();
        Assert.NotNull(vm.LastRunOptimizeTask);
        Assert.True(vm.Ui.Running);

        vm.Stop();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.LastRunOptimizeTask!);

        Assert.False(vm.Ui.Running);
        Assert.Contains("停止しました", vm.Ui.Message);
    }

    [Fact]
    public void Stop_WhileRunningFlagSet_ResetsRunningAndLogsWhichJob()
    {
        var fake = new FakeOptimizationService();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.BeginBoardJob("勤務表づくり");
        vm.Ui.Running = true;

        vm.Stop();

        Assert.False(vm.Ui.Running);
        Assert.Equal("停止しました", vm.Ui.Message);
        Assert.Contains(vm.Ui.OpLog, l => l.Contains("停止を押しました") && l.Contains("勤務表づくり"));
    }

    /// <summary>[Android vm-7] 停止で入力の盤面へ戻すとき、一度も計算していない盤面を「計算済み」にしない（実行前の旗へ戻す）。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledRun_RestoresEngineRanOfTheInputBoard(bool engineRanBefore)
    {
        var fake = new FakeOptimizationService { ThrowInstead = new OperationCanceledException() };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.Ui.EngineRan = engineRanBefore;

        vm.RunV6FullOptimizeThroughSheet();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.LastRunOptimizeTask!);

        Assert.Equal(engineRanBefore, vm.Ui.EngineRan);
        Assert.False(vm.Ui.HasResult);   // 実行前に結果なし→停止しても結果なし
    }

    [Fact]
    public async Task SoftPolish_Cancelled_RestoresEngineRanOfTheInputBoard()
    {
        var fake = new FakeOptimizationService { ThrowInsteadOnSoftPolish = new OperationCanceledException() };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunSoftPolish();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.LastRunSoftPolishTask!);

        Assert.False(vm.Ui.EngineRan);
    }

    /// <summary>[Android vm-6] 通常の実行が採用前に失敗したら、進捗が書いた途中の件数を入力の盤面の件数へ戻し、
    /// 「結果あり」も実行前の値へ戻す（旧: 途中の件数と HasResult=false が残った）。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedRun_RecountsTheInputBoardAndRestoresHasResult(bool hadResult)
    {
        var fake = new FakeOptimizationService { ThrowInstead = new InvalidOperationException("boom") };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.Ui.HasResult = hadResult;
        vm.Ui.BestHard = 99;   // 進捗が書いた途中の件数を模す

        vm.RunV6FullOptimizeThroughSheet();
        await vm.LastRunOptimizeTask!;

        Assert.Equal(0, vm.Ui.BestHard);   // 入力（制約なし）の件数
        Assert.Equal(hadResult, vm.Ui.HasResult);
        Assert.True(vm.Ui.MessageIsError);
        Assert.Contains("つくれませんでした", vm.Ui.Message);
    }

    /// <summary>[Android 統合後レビュー] 停止・失敗は「結果あり」を実行前の値へ戻す（旧: 最適化の停止は常に true、
    /// 仕上げの失敗・下書きの停止/失敗は false のまま）。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StoppedRun_RestoresHasResult(bool hadResult)
    {
        var fake = new FakeOptimizationService { ThrowInstead = new OperationCanceledException() };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.Ui.HasResult = hadResult;

        vm.RunV6FullOptimizeThroughSheet();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.LastRunOptimizeTask!);

        Assert.Equal(hadResult, vm.Ui.HasResult);
    }

    [Fact]
    public async Task FailedSoftPolish_RestoresHasResult()
    {
        var fake = new FakeOptimizationService { ThrowInsteadOnSoftPolish = new InvalidOperationException("boom") };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.Ui.HasResult = true;

        vm.RunSoftPolish();
        await vm.LastRunSoftPolishTask!;

        Assert.True(vm.Ui.HasResult);
        Assert.True(vm.Ui.MessageIsError);
    }

    /// <summary>仕上げの盤面を採ったあとの処理で投げたら「整えられませんでした」とは言わず、今の盤面で数え直す（Kotlin <c>runSoftPolish</c>）。</summary>
    [Fact]
    public async Task SoftPolish_FailureAfterAdoptingTheBoardSaysTheTableIsTheNewOne()
    {
        var fake = new FakeOptimizationService();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        var thrown = false;
        vm.Ui.PropertyChanged += (_, e) =>
        {
            if (thrown || e.PropertyName != nameof(UiState.RunSummary) || vm.Ui.RunSummary is null) return;
            thrown = true;
            throw new InvalidOperationException("late");
        };

        vm.RunSoftPolish();
        await vm.LastRunSoftPolishTask!;

        Assert.True(thrown);
        Assert.False(vm.Ui.Running);
        Assert.True(vm.Ui.HasResult);
        Assert.True(vm.Ui.EngineRan);
        Assert.True(vm.Ui.MessageIsError);
        Assert.StartsWith("整え終わりましたが、最後の処理でエラーが起きました（", vm.Ui.Message);
    }

    /// <summary>[Android vm-4] 完了カードの前後比較は、その後に盤面が変わる操作・次の実行の開始で消す。</summary>
    [Fact]
    public async Task RunSummaryIsDroppedByTheNextEditAndByTheNextRun()
    {
        var resultSchedule = new[] { new[] { 1, 0, 0, 0, 0, 0, 0 }, new[] { 0, 0, 0, 0, 0, 0, 0 } };
        var fake = new FakeOptimizationService
        {
            Result = (_, _) => new V6FinalPort.ActionResult(resultSchedule.Copy2D(), Report(0, 0), "test:Fake",
                new V6FinalPort.BusyDetail("Fake", "2名 x 7日", "HARD 0件"), Array.Empty<MirrorLog>()),
        };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };

        vm.RunV6FullOptimizeThroughSheet();
        await vm.LastRunOptimizeTask!;
        Assert.NotNull(vm.Ui.RunSummary);
        vm.SetCell(1, 1, 1);
        Assert.Null(vm.Ui.RunSummary);

        vm.RunV6FullOptimizeThroughSheet();
        await vm.LastRunOptimizeTask!;
        Assert.NotNull(vm.Ui.RunSummary);
        fake.ThrowInstead = new InvalidOperationException("boom");
        vm.RunV6FullOptimizeThroughSheet();
        Assert.Null(vm.Ui.RunSummary);   // 開始の時点で消す
        await vm.LastRunOptimizeTask!;
    }

    private (FakeOptimizationService, MagiViewModel) PreRunVm()
    {
        var st = StateJsonSerializer.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "oct2026_grid_state.json")));
        var fake = new FakeOptimizationService
        {
            Result = (_, sched) => new V6FinalPort.ActionResult(
                Schedule: sched, Report: Report(hard: 0, total: 0), Phase: "test:Fake",
                BusyDetail: new V6FinalPort.BusyDetail("Fake", "", ""), Logs: Array.Empty<MirrorLog>()),
        };
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = st, _currentSchedule = st.Schedule.ToIntArray2D() };
        return (fake, vm);
    }

    /// <summary>[つくる前の確認] 消えない項目がある盤面では本実行を始めずにシートを出す。</summary>
    [Fact]
    public void PreRunGate_ShowsSheetAndDoesNotStart()
    {
        var (fake, vm) = PreRunVm();
        vm.RunV6FullOptimize();
        Assert.NotNull(vm.Ui.PreRunCheck);
        Assert.True(vm.Ui.PreRunCheck!.NeedsSheet);
        Assert.Null(vm.LastRunOptimizeTask);
        Assert.Equal(0, fake.OptimizeCallCount);
    }

    /// <summary>[Android 3.672.0] 直す項目が無い盤面でも、作成の前に「勤務表を作成する」シートを出して止まる（自動で行うこと・保持するもの・時間を見せる）。</summary>
    [Fact]
    public void PreRunGate_ShowsTheSheetEvenWithoutIssues()
    {
        var fake = new FakeOptimizationService();
        var vm = new MagiViewModel(fake) { DataDir = FreshTempDir(), _state = MinimalState.Build(), _currentSchedule = MinimalState.BuildSchedule() };
        vm.RunV6FullOptimize();
        Assert.NotNull(vm.Ui.PreRunCheck);
        Assert.False(vm.Ui.PreRunCheck!.NeedsSheet);
        Assert.Null(vm.LastRunOptimizeTask);
        Assert.Equal(0, fake.OptimizeCallCount);
    }

    /// <summary>「勤務表を作成」は 1 タップで始まり、同じ指紋のあいだは再び止めない。閉じただけなら次も出す。</summary>
    [Fact]
    public async Task PreRunGate_ProceedStartsAndSameFingerprintIsNotReshown()
    {
        var (fake, vm) = PreRunVm();
        vm.RunV6FullOptimize();
        vm.DismissPreRun();
        Assert.Null(vm.Ui.PreRunCheck);
        vm.RunV6FullOptimize();
        Assert.NotNull(vm.Ui.PreRunCheck);

        vm.ProceedPreRun();
        Assert.Null(vm.Ui.PreRunCheck);
        Assert.NotNull(vm.LastRunOptimizeTask);
        await vm.LastRunOptimizeTask!;
        Assert.Equal(1, fake.OptimizeCallCount);

        vm.RunV6FullOptimize();
        Assert.Null(vm.Ui.PreRunCheck);
        await vm.LastRunOptimizeTask!;
        Assert.Equal(2, fake.OptimizeCallCount);
    }
}
