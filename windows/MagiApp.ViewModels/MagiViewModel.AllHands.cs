using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>「全員がそろう日を増やすと」の試算（Kotlin <c>MagiViewModelAllHands.kt</c>）。形は MagiViewModel.RestCap.cs と同じ。勤務表を替えるのは［この表にする］だけ。</summary>
public partial class MagiViewModel
{
    private CancellationTokenSource? _allHandsCts;
    private long _allHandsSeq;
    private TrialCtx? _allHandsCtx;
    private AllHandsView? _allHandsResult;

    /// <summary>[テスト可視性のための追加] 解き直しの差し替えと、背後の Task。</summary>
    internal Func<Func<bool>, AllHandsTrial.Solver>? AllHandsSolverForTest { get; set; }
    internal Task? LastAllHandsTask { get; private set; }

    /// <summary>そろわない期間。ルールが無い・CP-SAT が使えないときは空＝カードを出さない。</summary>
    public IReadOnlyList<AllHandsTrial.Gap> AllHandsGaps()
    {
        if (_state is not { ConsAllHands.Count: > 0 } st || _currentSchedule is not { } b) return Array.Empty<AllHandsTrial.Gap>();
        if (AllHandsSolverForTest is null && !CpsatBridge.Available) return Array.Empty<AllHandsTrial.Gap>();
        if (b.Length != st.StaffCount || b.Any(r => r.Length != st.DayCount)) return Array.Empty<AllHandsTrial.Gap>();
        return AllHandsTrial.Gaps(ScheduleUtil.CachedProblem(st), b);
    }

    public IReadOnlyList<string> AllHandsGroupNames() => _state?.Groups.Select(g => g.Name).ToList() ?? new List<string>();

    public void StartAllHandsTrial()
    {
        if (_state is not { } st || _currentSchedule is not { } b) return;
        if (OptimizeInFlight()) return;
        var gaps = AllHandsGaps();
        if (gaps.Count == 0) return;
        CancelWishTrial();
        CancelDayTrials();
        _allHandsCts?.Cancel();
        var seq = ++_allHandsSeq;
        var cts = new CancellationTokenSource();
        _allHandsCts = cts;
        var ctx = new TrialCtx(st, BoardKey(b));
        _allHandsCtx = ctx;
        _allHandsResult = new AllHandsView(Array.Empty<AllHandsTrial.Row>(), gaps.Count, Running: true, Stale: false, Failed: false);
        Ui.AllHandsBusy = true;
        Ui.AllHandsRev++;
        LogOp("I", $"全員がそろう日の試算 開始（{gaps.Count}か所）");
        LastAllHandsTask = AllHandsCoreAsync(st, b.Copy2D(), gaps, ctx, seq, cts.Token);
    }

    private async Task AllHandsCoreAsync(MagiState st, int[][] board, IReadOnlyList<AllHandsTrial.Gap> gaps, TrialCtx ctx, long seq, CancellationToken ct)
    {
        try
        {
            bool Stop() => ct.IsCancellationRequested;
            var solver = AllHandsSolverForTest?.Invoke(Stop) ?? AllHandsTrial.Cpsat(Stop);
            var p = ScheduleUtil.CachedProblem(st);
            var before = await Task.Run(() => UnifiedViolationChecker.Check(st, board));
            foreach (var g in gaps)
            {
                // 途中で設定か勤務表が変わったら、残りは古い盤面の答えになる＝やめる。
                if (seq != _allHandsSeq || !CtxMatches(ctx)) break;
                var row = await Task.Run(() => AllHandsTrial.TryGap(st, p, board, before, g, solver));
                if (seq != _allHandsSeq) return;
                if (row is null) { _allHandsResult = _allHandsResult! with { Failed = true }; break; }
                _allHandsResult = _allHandsResult! with { Rows = _allHandsResult.Rows.Append(row).ToList() };
                Ui.AllHandsRev++;
            }
        }
        catch (Exception e)
        {
            LogOp("W", $"全員がそろう日の試算 失敗: {e.GetType().Name}: {e.Message}");
            if (seq == _allHandsSeq) _allHandsResult = _allHandsResult! with { Failed = true };
        }
        finally
        {
            if (seq == _allHandsSeq) FinishAllHandsTrial();
        }
    }

    private void FinishAllHandsTrial()
    {
        if (_allHandsResult is { } v)
        {
            _allHandsResult = v with { Running = false };
            LogOp("I", $"全員がそろう日の試算 終了 {v.Done}/{v.Total}か所 " + string.Join(", ", v.Rows.Select(r =>
                $"{r.Gap.From + 1}-{r.Gap.To + 1}日 " + (r.Fix is { } f ? $"{(long)f.Before}→{(long)f.After}" : "なし"))));
        }
        Ui.AllHandsBusy = false;
        Ui.AllHandsRev++;
    }

    /// <summary>計算だけ止める。試し終えた所の結果は残す（正しさは読むときの照合が守る）。</summary>
    public void CancelAllHandsTrial()
    {
        if (!Ui.AllHandsBusy) return;
        _allHandsCts?.Cancel();
        ++_allHandsSeq;
        FinishAllHandsTrial();
    }

    public AllHandsView? AllHandsViewNow() => _allHandsResult is { } v ? (CtxMatches(_allHandsCtx) ? v : v with { Stale = true }) : null;

    /// <summary>試算の盤面を勤務表にする（元に戻せる）。試したあとで勤務表か設定が変わっていれば何もしない。</summary>
    public void ApplyAllHands(AllHandsTrial.Row row)
    {
        if (_state is not { } st || row.Fix is not { } fix) return;
        if (OptimizeInFlight()) { Ui.Message = BusyEditMessage(); Ui.MessageIsError = true; return; }
        if (!CtxMatches(_allHandsCtx)) { Ui.Message = RestCapText.StaleText; Ui.MessageIsError = true; return; }
        CancelDayTrials();
        ReplaceBoard(st, fix.Board.Copy2D(), $"全員がそろう日（{AllHandsText.Range(row.Gap, st.StartDate)}）");
    }
}
