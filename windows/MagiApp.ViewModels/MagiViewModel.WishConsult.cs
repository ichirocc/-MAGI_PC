using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>「相談すると良くなる希望」の試算（Kotlin <c>MagiViewModelWishConsult.kt</c>）。形は MagiViewModel.NeedTrial.cs と同じで、state・勤務表・Undo には書かない。</summary>
public partial class MagiViewModel
{
    private CancellationTokenSource? _wishConsultCts;
    private long _wishConsultSeq;
    private TrialCtx? _wishConsultCtx;
    private WishConsultView? _wishConsultResult;

    /// <summary>[テスト可視性のための追加] 解き直しの差し替えと、背後の Task。</summary>
    internal Func<Func<bool>, WishConsult.Solver>? WishConsultSolverForTest { get; set; }
    internal Task? LastWishConsultTask { get; private set; }

    /// <summary>試す希望。CP-SAT が使えない PC では空＝カードを出さない。</summary>
    public IReadOnlyList<WishConsult.Cell> WishConsultCells() =>
        _state is { } st && (WishConsultSolverForTest is not null || CpsatBridge.Available) ? WishConsult.Cells(st) : Array.Empty<WishConsult.Cell>();

    public void StartWishConsult()
    {
        if (_state is not { } st || _currentSchedule is not { } b || OptimizeInFlight()) return;
        var cells = WishConsultCells();
        if (cells.Count == 0) return;
        CancelWishTrial();
        CancelDayTrials();
        _wishConsultCts?.Cancel();
        var seq = ++_wishConsultSeq;
        var cts = new CancellationTokenSource();
        _wishConsultCts = cts;
        var ctx = new TrialCtx(st, BoardKey(b));
        _wishConsultCtx = ctx;
        _wishConsultResult = new WishConsultView(Array.Empty<WishConsult.Row>(), cells.Count, Running: true, Stale: false, Failed: false);
        Ui.WishConsultBusy = true;
        Ui.WishConsultRev++;
        LogOp("I", $"相談する希望の試算 開始（{cells.Count}件）");
        LastWishConsultTask = WishConsultCoreAsync(st, b.Copy2D(), cells, ctx, seq, cts);
    }

    private async Task WishConsultCoreAsync(MagiState st, int[][] board, IReadOnlyList<WishConsult.Cell> cells, TrialCtx ctx, long seq, CancellationTokenSource cts)
    {
        try
        {
            bool Stop() => cts.IsCancellationRequested;
            var solver = WishConsultSolverForTest?.Invoke(Stop) ?? WishConsult.Cpsat(Stop);
            IReadOnlyList<WishConsult.Row> done = Array.Empty<WishConsult.Row>();
            var run = Task.Run(() => WishConsult.Run(st, board, cells, WishConsult.Threads, solver, Stop, rows => Volatile.Write(ref done, rows)));
            // 終わった分は別スレッドで増える＝0.2 秒ごとに読んで画面へ出す。途中で設定か勤務表が変わったら、残りは古い盤面の答えになる＝やめる。
            while (await Task.WhenAny(run, Task.Delay(200)) != run)
            {
                if (seq != _wishConsultSeq) continue;
                if (!CtxMatches(ctx)) cts.Cancel();
                var rows = Volatile.Read(ref done);
                if (rows.Count == _wishConsultResult!.Done) continue;
                _wishConsultResult = _wishConsultResult with { Rows = rows };
                Ui.WishConsultRev++;
            }
            var o = await run;
            if (seq == _wishConsultSeq)
                _wishConsultResult = o is null ? _wishConsultResult! with { Failed = true } : _wishConsultResult! with { Rows = o.Rows, Unsettled = o.Unsettled };
        }
        catch (Exception e)
        {
            LogOp("W", $"相談する希望の試算 失敗: {e.GetType().Name}: {e.Message}");
            if (seq == _wishConsultSeq) _wishConsultResult = _wishConsultResult! with { Failed = true };
        }
        finally
        {
            if (seq == _wishConsultSeq) FinishWishConsult();
        }
    }

    private void FinishWishConsult()
    {
        if (_wishConsultResult is { } v)
        {
            _wishConsultResult = v with { Running = false };
            LogOp("I", $"相談する希望の試算 終了 {v.Done}/{v.Total}件 " + (v.Unsettled ? "（希望を外さない解き直しで良くなった＝比べない）" : "") +
                string.Join(", ", WishConsultText.Groups(v.Rows).Take(WishConsultText.Show).Select(g => $"{g.Day + 1}日 {OpSy(g.Best.Cell.Shift)} {g.Best.DropPercent}%・必須{g.Best.Hard}")));
        }
        Ui.WishConsultBusy = false;
        Ui.WishConsultRev++;
    }

    /// <summary>計算だけ止める。試し終えた希望の結果は残す（正しさは読むときの照合が守る）。</summary>
    public void CancelWishConsult()
    {
        if (!Ui.WishConsultBusy) return;
        _wishConsultCts?.Cancel();
        ++_wishConsultSeq;
        FinishWishConsult();
    }

    public WishConsultView? WishConsultViewNow() => _wishConsultResult is { } v ? (CtxMatches(_wishConsultCtx) ? v : v with { Stale = true }) : null;
}
