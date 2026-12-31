using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>「上限超過・下限割れを減らすと」の試算（Kotlin <c>MagiViewModelRangeFix.kt</c>）。形は MagiViewModel.RestCap.cs と同じ。勤務表を替えるのは［この表にする］だけ。</summary>
public partial class MagiViewModel
{
    private CancellationTokenSource? _rangeFixCts;
    private long _rangeFixSeq;
    private TrialCtx? _rangeFixCtx;
    private RangeFixView? _rangeFixResult;

    /// <summary>[テスト可視性のための追加] 解き直しの差し替えと、背後の Task。</summary>
    internal Func<Func<bool>, RangeFixTrial.Solver>? RangeFixSolverForTest { get; set; }
    internal Task? LastRangeFixTask { get; private set; }

    /// <summary>個人の上限・下限から外れている所。無い・CP-SAT が使えないときは空＝カードを出さない。</summary>
    public IReadOnlyList<RangeFixTrial.Spot> RangeFixSpots()
    {
        if (_state is not { StaffRange.Count: > 0 } st || _currentSchedule is not { } b) return Array.Empty<RangeFixTrial.Spot>();
        if (RangeFixSolverForTest is null && !CpsatBridge.Available) return Array.Empty<RangeFixTrial.Spot>();
        if (b.Length != st.StaffCount || b.Any(r => r.Length != st.DayCount)) return Array.Empty<RangeFixTrial.Spot>();
        return RangeFixTrial.Spots(ScheduleUtil.CachedProblem(st), b);
    }

    public void StartRangeFixTrial()
    {
        if (_state is not { } st || _currentSchedule is not { } b) return;
        if (OptimizeInFlight()) return;
        var spots = RangeFixSpots();
        if (spots.Count == 0) return;
        CancelWishTrial();
        CancelDayTrials();
        _rangeFixCts?.Cancel();
        var seq = ++_rangeFixSeq;
        var cts = new CancellationTokenSource();
        _rangeFixCts = cts;
        var ctx = new TrialCtx(st, BoardKey(b));
        _rangeFixCtx = ctx;
        _rangeFixResult = new RangeFixView(Array.Empty<RangeFixTrial.Row>(), spots.Count, Running: true, Stale: false, Failed: false);
        Ui.RangeFixBusy = true;
        Ui.RangeFixRev++;
        LogOp("I", $"上限超過・下限割れの試算 開始（{spots.Count}か所）");
        LastRangeFixTask = RangeFixCoreAsync(st, b.Copy2D(), spots, ctx, seq, cts.Token);
    }

    private async Task RangeFixCoreAsync(MagiState st, int[][] board, IReadOnlyList<RangeFixTrial.Spot> spots, TrialCtx ctx, long seq, CancellationToken ct)
    {
        try
        {
            bool Stop() => ct.IsCancellationRequested;
            var solver = RangeFixSolverForTest?.Invoke(Stop) ?? RangeFixTrial.Cpsat(Stop);
            var p = ScheduleUtil.CachedProblem(st);
            var before = await Task.Run(() => UnifiedViolationChecker.Check(st, board));
            foreach (var s in spots)
            {
                // 途中で設定か勤務表が変わったら、残りは古い盤面の答えになる＝やめる。
                if (seq != _rangeFixSeq || !CtxMatches(ctx)) break;
                var row = await Task.Run(() => RangeFixTrial.TrySpot(st, p, board, before, s, solver));
                if (seq != _rangeFixSeq) return;
                if (row is null) { _rangeFixResult = _rangeFixResult! with { Failed = true }; break; }
                _rangeFixResult = _rangeFixResult! with { Rows = _rangeFixResult.Rows.Append(row).ToList() };
                Ui.RangeFixRev++;
            }
        }
        catch (Exception e)
        {
            LogOp("W", $"上限超過・下限割れの試算 失敗: {e.GetType().Name}: {e.Message}");
            if (seq == _rangeFixSeq) _rangeFixResult = _rangeFixResult! with { Failed = true };
        }
        finally
        {
            if (seq == _rangeFixSeq) FinishRangeFixTrial();
        }
    }

    private void FinishRangeFixTrial()
    {
        if (_rangeFixResult is { } v)
        {
            _rangeFixResult = v with { Running = false };
            LogOp("I", $"上限超過・下限割れの試算 終了 {v.Done}/{v.Total}か所 " + string.Join(", ", v.Rows.Select(r =>
                $"職員{r.Spot.Staff + 1}・シフト{r.Spot.Shift + 1} " + (r.Fix is { } f ? $"{(long)f.Before}→{(long)f.After}" : "なし"))));
        }
        Ui.RangeFixBusy = false;
        Ui.RangeFixRev++;
    }

    /// <summary>計算だけ止める。試し終えた所の結果は残す（正しさは読むときの照合が守る）。</summary>
    public void CancelRangeFixTrial()
    {
        if (!Ui.RangeFixBusy) return;
        _rangeFixCts?.Cancel();
        ++_rangeFixSeq;
        FinishRangeFixTrial();
    }

    public RangeFixView? RangeFixViewNow() => _rangeFixResult is { } v ? (CtxMatches(_rangeFixCtx) ? v : v with { Stale = true }) : null;

    /// <summary>試算の盤面を勤務表にする（元に戻せる）。試したあとで勤務表か設定が変わっていれば何もしない。</summary>
    public void ApplyRangeFix(RangeFixTrial.Row row)
    {
        if (_state is not { } st || row.Fix is not { } fix) return;
        if (OptimizeInFlight()) { Ui.Message = BusyEditMessage(); Ui.MessageIsError = true; return; }
        if (!CtxMatches(_rangeFixCtx)) { Ui.Message = RestCapText.StaleText; Ui.MessageIsError = true; return; }
        CancelDayTrials();
        ReplaceBoard(st, fix.Board.Copy2D(), $"回数を直した表（{RangeFixText.Who(row.Spot, Ui.StaffNames, Ui.ShiftSymbols)}）");
    }
}
