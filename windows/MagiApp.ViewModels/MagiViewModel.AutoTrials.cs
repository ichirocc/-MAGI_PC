using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>「つくり終わったあとの自動の試算」（Kotlin <c>MagiViewModelAutoTrials.kt</c>・<c>AutoTrialsText.kt</c>）。分析の試算の札を、押さなくても上から順に
/// 計算しておく。設定・希望・勤務表は変えない。省電力・発熱・画面の外での停止は端末だけ＝PC は持ち時間だけで止める。</summary>
public partial class MagiViewModel
{
    /// <summary>全部合わせた持ち時間。超えたら、試し終えた分だけを残して止める。</summary>
    internal const long AutoTrialsMaxMs = 180_000L;
    private const int AutoTrialsTickMs = 500;
    private const int AutoTrialsWaitMs = 1_500;

    private CancellationTokenSource? _autoTrialCts;
    private bool _startingAutoTrial;
    /// <summary>[テスト可視性のための追加] 持ち時間・始める前の待ちの差し替えと、背後の Task。</summary>
    internal long? AutoTrialsMaxMsForTest { get; set; }
    internal int? AutoTrialsWaitMsForTest { get; set; }
    internal Task? LastAutoTrialsTask { get; private set; }

    private sealed record AutoTrial(string Title, Func<bool> Ready, Action Start, Func<Task?> Job);

    private IReadOnlyList<AutoTrial> AutoTrials() => new[]
    {
        new AutoTrial(RestCapText.Title, () => RestCapDays().Count > 0, StartRestCapTrial, () => LastRestCapTask),
        new AutoTrial(NeedTrialText.Title, NeedTrialReady, StartNeedTrial, () => LastNeedTrialTask),
        new AutoTrial(FreeDayFloorText.Title, FreeFloorReady, StartFreeFloor, () => LastFreeFloorTask),
        new AutoTrial(AllHandsText.Title, () => AllHandsGaps().Count > 0, StartAllHandsTrial, () => LastAllHandsTask),
        // 件数が多く長いので最後。必須違反が残る間は札を出さない（分析の画面と同じ）。
        new AutoTrial(WishConsultText.Title, () => Ui.BestHard == 0 && WishConsultCells().Count > 0, StartWishConsult, () => LastWishConsultTask),
    };

    /// <summary>作成が終わった直後に呼ぶ。必須違反の原因・代行・直し方の探索が先に走っていれば、終わってから始める（CPU を取り合うと試算の比べが狂う。代行は勤務表も替える）。</summary>
    internal void StartAutoTrials()
    {
        _autoTrialCts?.Cancel();
        var cts = _autoTrialCts = new CancellationTokenSource();
        LastAutoTrialsTask = AutoTrialsCoreAsync(cts.Token);
    }

    private async Task AutoTrialsCoreAsync(CancellationToken ct)
    {
        try
        {
            // 作成の後始末と、結果の表示をきっかけに始まる代行・直し方の探索を待つ。
            await Task.Delay(AutoTrialsWaitMsForTest ?? AutoTrialsWaitMs, ct);
            while (OptimizeInFlight() || LastHardCauseTask is { IsCompleted: false } || Ui.AgentRunning || Ui.FixSearching) await Task.Delay(AutoTrialsTickMs, ct);
            if (_state is not { } st || _currentSchedule is not { } b) return;
            var ctx = new TrialCtx(st, BoardKey(b));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var max = AutoTrialsMaxMsForTest ?? AutoTrialsMaxMs;
            var ran = new List<string>();
            var timeUp = false;
            foreach (var t in AutoTrials())
            {
                timeUp = clock.ElapsedMilliseconds >= max;
                if (timeUp || !CtxMatches(ctx) || OptimizeInFlight()) break;
                if (!t.Ready()) continue;
                _startingAutoTrial = true;
                try { t.Start(); } finally { _startingAutoTrial = false; }
                ran.Add(t.Title);
                while (t.Job() is { IsCompleted: false } job)
                {
                    await Task.WhenAny(job, Task.Delay(AutoTrialsTickMs, ct));
                    ct.ThrowIfCancellationRequested();
                    timeUp = !job.IsCompleted && clock.ElapsedMilliseconds >= max;
                    if (timeUp) { StopDayTrials(); break; }
                }
                if (timeUp) break;
            }
            if (ran.Count > 0 || timeUp) LogOp("I", AutoTrialsLog(clock.ElapsedMilliseconds / 1000, ran, timeUp ? $"{max / 1000}秒たった" : null));
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>終わりの操作ログ 1 行。</summary>
    internal static string AutoTrialsLog(long seconds, IReadOnlyList<string> ran, string? why) =>
        $"自動の試算 終了 {seconds}秒: {(ran.Count == 0 ? "なし" : string.Join("・", ran))}" + (why is null ? "" : $"（途中で止めた: {why}）");
}
