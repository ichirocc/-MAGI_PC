using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>「指定シフト以外の日」が残る理由（Kotlin <c>MagiViewModelFreeDayFloor.kt</c>）。形は MagiViewModel.NeedTrial.cs と同じで、state・勤務表・Undo には書かない。</summary>
public partial class MagiViewModel
{
    private CancellationTokenSource? _freeFloorCts;
    private long _freeFloorSeq;
    private TrialCtx? _freeFloorCtx;
    private FreeDayFloorView? _freeFloorResult;

    /// <summary>[テスト可視性のための追加] 解き方の差し替えと、背後の Task。</summary>
    internal Func<Func<bool>, FreeDayFloor.Solver>? FreeFloorSolverForTest { get; set; }
    internal Task? LastFreeFloorTask { get; private set; }

    /// <summary>CP-SAT が使え、このルールの不足が残っているか。どちらかが無ければカードを出さない。</summary>
    public bool FreeFloorReady() => (FreeFloorSolverForTest is not null || CpsatBridge.Available) && Ui.Breakdown.GetValueOrDefault("freeDay") > 0;

    public void StartFreeFloor()
    {
        if (_state is not { } st || _currentSchedule is not { } b) return;
        if (OptimizeInFlight()) return;
        CancelWishTrial();
        CancelDayTrials();
        _freeFloorCts?.Cancel();
        var seq = ++_freeFloorSeq;
        var cts = new CancellationTokenSource();
        _freeFloorCts = cts;
        var ctx = new TrialCtx(st, BoardKey(b));
        _freeFloorCtx = ctx;
        _freeFloorResult = new FreeDayFloorView(Ui.Breakdown.GetValueOrDefault("freeDay"), null, Array.Empty<FreeDayFloor.Row>(), Running: true, Stale: false, Failed: false);
        Ui.FreeFloorBusy = true;
        Ui.FreeFloorRev++;
        LogOp("I", "指定シフト以外の日の最少 開始");
        LastFreeFloorTask = FreeFloorCoreAsync(st, b.Copy2D(), ctx, seq, cts.Token);
    }

    private async Task FreeFloorCoreAsync(MagiState st, int[][] board, TrialCtx ctx, long seq, CancellationToken ct)
    {
        try
        {
            bool Stop() => ct.IsCancellationRequested;
            var solver = FreeFloorSolverForTest?.Invoke(Stop) ?? FreeDayFloor.Cpsat(Stop);
            var (now, bas) = await Task.Run(() => (FreeDayFloor.Now(st, board), FreeDayFloor.Base(st, board, solver)));
            if (seq != _freeFloorSeq) return;
            _freeFloorResult = _freeFloorResult! with { Now = now, Span = bas?.Span, Failed = bas is null };
            Ui.FreeFloorRev++;
            if (bas is null || bas.Span.Hi == 0) return;
            foreach (var k in FreeDayFloor.Kinds)
            {
                // 途中で設定か勤務表が変わったら、残りは古い盤面の答えになる＝やめる。
                if (!CtxMatches(ctx)) break;
                var row = await Task.Run(() => FreeDayFloor.Cause(st, board, bas, k, solver));
                if (seq != _freeFloorSeq) return;
                if (row is null) continue;
                _freeFloorResult = _freeFloorResult! with { Rows = _freeFloorResult.Rows.Append(row).ToList() };
                Ui.FreeFloorRev++;
            }
        }
        catch (Exception e)
        {
            LogOp("W", $"指定シフト以外の日の最少 失敗: {e.GetType().Name}: {e.Message}");
            if (seq == _freeFloorSeq) _freeFloorResult = _freeFloorResult! with { Failed = true };
        }
        finally
        {
            if (seq == _freeFloorSeq) FinishFreeFloor(stopped: false);
        }
    }

    private void FinishFreeFloor(bool stopped)
    {
        if (_freeFloorResult is { } v)
        {
            _freeFloorResult = v with { Running = false, Stopped = stopped };
            static string Txt(FreeDayFloor.Span? s) => s is null ? "不明" : $"{s.Lo}〜{s.Hi}日";
            LogOp("I", $"指定シフト以外の日の最少 終了 いま{v.Now}日・最少{Txt(v.Span)} " + string.Join(", ", v.Rows.Select(r => $"{FreeDayFloorText.KindName(r.Kind)}なし{Txt(r.Span)}")));
        }
        Ui.FreeFloorBusy = false;
        Ui.FreeFloorRev++;
    }

    /// <summary>計算だけ止める。分かった分は残す（正しさは読むときの照合が守る）。</summary>
    public void CancelFreeFloor()
    {
        if (!Ui.FreeFloorBusy) return;
        _freeFloorCts?.Cancel();
        ++_freeFloorSeq;
        FinishFreeFloor(stopped: true);
    }

    public FreeDayFloorView? FreeFloorViewNow() => _freeFloorResult is { } v ? (CtxMatches(_freeFloorCtx) ? v : v with { Stale = true }) : null;
}
