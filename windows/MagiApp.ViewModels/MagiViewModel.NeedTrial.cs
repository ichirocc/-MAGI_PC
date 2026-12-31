using System.Globalization;
using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>「必要人数を減らすと良くなる日」の試算（Kotlin <c>MagiViewModelNeedTrial.kt</c>）。形は MagiViewModel.RestCap.cs と同じで、state・勤務表・Undo には書かない。</summary>
public partial class MagiViewModel
{
    private CancellationTokenSource? _needTrialCts;
    private long _needTrialSeq;
    private TrialCtx? _needTrialCtx;
    private NeedTrialView? _needTrialResult;

    /// <summary>[テスト可視性のための追加] 解き直しの差し替えと、背後の Task。</summary>
    internal Func<Func<bool>, RestCapTrial.Solver>? NeedTrialSolverForTest { get; set; }
    internal Task? LastNeedTrialTask { get; private set; }

    /// <summary>CP-SAT が使え、必要人数が 1 人以上のシフトがあるか。無ければカードを出さない。</summary>
    public bool NeedTrialReady() =>
        _state is { } st && (NeedTrialSolverForTest is not null || CpsatBridge.Available) &&
        st.Shifts.Select(s => s.Need1).Concat(st.NeedDay1.Values)
            .Any(v => int.TryParse(v?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && n >= 1);

    public void StartNeedTrial()
    {
        if (_state is not { } st || _currentSchedule is not { } b) return;
        if (OptimizeInFlight() || !NeedTrialReady()) return;
        CancelWishTrial();
        CancelDayTrials();
        _needTrialCts?.Cancel();
        var seq = ++_needTrialSeq;
        var cts = new CancellationTokenSource();
        _needTrialCts = cts;
        var ctx = new TrialCtx(st, BoardKey(b));
        _needTrialCtx = ctx;
        _needTrialResult = new NeedTrialView(Array.Empty<NeedTrial.Row>(), null, Running: true, Stale: false, Failed: false);
        Ui.NeedTrialBusy = true;
        Ui.NeedTrialRev++;
        LogOp("I", "必要人数の試算 開始");
        LastNeedTrialTask = NeedTrialCoreAsync(st, b.Copy2D(), ctx, seq, cts.Token);
    }

    private async Task NeedTrialCoreAsync(MagiState st, int[][] board, TrialCtx ctx, long seq, CancellationToken ct)
    {
        try
        {
            bool Stop() => ct.IsCancellationRequested;
            var solver = NeedTrialSolverForTest?.Invoke(Stop) ?? RestCapTrial.Cpsat(Stop);
            var spots = await Task.Run(() => NeedTrial.Candidates(st, board, Stop));
            if (seq != _needTrialSeq) return;
            _needTrialResult = _needTrialResult! with { Total = spots.Count };
            Ui.NeedTrialRev++;
            if (spots.Count == 0) return;
            var (before, control) = await Task.Run(() => (UnifiedViolationChecker.Check(st, board), RestCapTrial.Control(st, board, solver)));
            if (seq != _needTrialSeq) return;
            if (control is not null && RestCapTrial.Unsettled(before, control))
            {
                _needTrialResult = _needTrialResult! with { Unsettled = true };
                return;
            }
            foreach (var s in spots)
            {
                // 途中で設定か勤務表が変わったら、残りは古い盤面の答えになる＝やめる。
                if (!CtxMatches(ctx)) break;
                var row = control is null ? null : await Task.Run(() => NeedTrial.TrySpot(st, board, s, control, solver));
                if (seq != _needTrialSeq) return;
                if (row is null) { _needTrialResult = _needTrialResult! with { Failed = true }; break; }
                _needTrialResult = _needTrialResult! with { Rows = _needTrialResult.Rows.Append(row).ToList() };
                Ui.NeedTrialRev++;
            }
        }
        catch (Exception e)
        {
            LogOp("W", $"必要人数の試算 失敗: {e.GetType().Name}: {e.Message}");
            if (seq == _needTrialSeq) _needTrialResult = _needTrialResult! with { Failed = true };
        }
        finally
        {
            if (seq == _needTrialSeq) FinishNeedTrial();
        }
    }

    private void FinishNeedTrial()
    {
        if (_needTrialResult is { } v)
        {
            _needTrialResult = v with { Running = false };
            LogOp("I", $"必要人数の試算 終了 {v.Done}/{v.Total?.ToString(CultureInfo.InvariantCulture) ?? "-"}か所 " + (v.Unsettled ? "（設定を変えない解き直しで良くなった＝比べない）" : "") +
                string.Join(", ", v.Rows.Select(r => $"{r.Spot.Day + 1}日 {OpSy(r.Spot.Shift)} {r.DropPercent}%・{r.Before}→{r.After}人・必須{r.Hard}")));
        }
        Ui.NeedTrialBusy = false;
        Ui.NeedTrialRev++;
    }

    /// <summary>計算だけ止める。試し終えた所の結果は残す（正しさは読むときの照合が守る）。</summary>
    public void CancelNeedTrial()
    {
        if (!Ui.NeedTrialBusy) return;
        _needTrialCts?.Cancel();
        ++_needTrialSeq;
        FinishNeedTrial();
    }

    /// <summary>分析の画面の試算（休の上限・必要人数・相談する希望・指定シフト以外の日の最少・全員がそろう日）をすべて止める。同時には走らせない＝CPU を取り合うと差が読めない。</summary>
    public void CancelDayTrials()
    {
        // 自動の試算が次の札を始めるときの後始末では、自動の試算そのものは止めない。
        if (!_startingAutoTrial) _autoTrialCts?.Cancel();
        StopDayTrials();
    }

    /// <summary>走っている試算の計算だけを止める（自動の試算の続きは止めない）。</summary>
    private void StopDayTrials()
    {
        CancelRestCapTrial();
        CancelNeedTrial();
        CancelWishConsult();
        CancelFreeFloor();
        CancelAllHandsTrial();
        CancelRangeFixTrial();
    }

    public NeedTrialView? NeedTrialViewNow() => _needTrialResult is { } v ? (CtxMatches(_needTrialCtx) ? v : v with { Stale = true }) : null;
}
