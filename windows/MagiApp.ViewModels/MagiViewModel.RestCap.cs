using MagiEngine.Model;
using MagiEngine.V6;

namespace MagiApp.ViewModels;

/// <summary>「休の上限を増やすと良くなる日」の試算（Kotlin <c>MagiViewModelRestCap.kt</c>、Android Issue 575）。state・勤務表・Undo には書かない。</summary>
public partial class MagiViewModel
{
    private CancellationTokenSource? _restCapCts;
    private long _restCapSeq;
    private TrialCtx? _restCapCtx;
    private RestCapView? _restCapResult;

    /// <summary>[テスト可視性のための追加] 解き直しの差し替えと、背後の Task。</summary>
    internal Func<Func<bool>, RestCapTrial.Solver>? RestCapSolverForTest { get; set; }
    internal Task? LastRestCapTask { get; private set; }

    /// <summary>試せる日（休の上限 0 の日）。CP-SAT が使えない環境では空＝カードを出さない。</summary>
    public IReadOnlyList<int> RestCapDays() =>
        _state is { } st && (RestCapSolverForTest is not null || CpsatBridge.Available) ? RestCapTrial.Days(st) : Array.Empty<int>();

    public int? RestShift() => _state is { } st ? ScheduleUtil.RestShiftIndex(st) : null;

    public void StartRestCapTrial()
    {
        if (_state is not { } st || _currentSchedule is not { } b) return;
        if (OptimizeInFlight()) return;
        var days = RestCapDays();
        if (days.Count == 0) return;
        CancelWishTrial();
        CancelNeedTrial();
        _restCapCts?.Cancel();
        var seq = ++_restCapSeq;
        var cts = new CancellationTokenSource();
        _restCapCts = cts;
        var ctx = new TrialCtx(st, BoardKey(b));
        _restCapCtx = ctx;
        _restCapResult = new RestCapView(Array.Empty<RestCapTrial.Row>(), days.Count, Running: true, Stale: false, Failed: false);
        Ui.RestCapBusy = true;
        Ui.RestCapRev++;
        LogOp("I", $"休の上限の試算 開始（{days.Count}日）");
        LastRestCapTask = RestCapCoreAsync(st, b.Copy2D(), days, ctx, seq, cts.Token);
    }

    private async Task RestCapCoreAsync(MagiState st, int[][] board, IReadOnlyList<int> days, TrialCtx ctx, long seq, CancellationToken ct)
    {
        try
        {
            bool Stop() => ct.IsCancellationRequested;
            var solver = RestCapSolverForTest?.Invoke(Stop) ?? RestCapTrial.Cpsat(Stop);
            var (before, control) = await Task.Run(() => (UnifiedViolationChecker.Check(st, board), RestCapTrial.Control(st, board, solver)));
            if (seq != _restCapSeq) return;
            if (control is not null && RestCapTrial.Unsettled(before, control))
            {
                _restCapResult = _restCapResult! with { Unsettled = true };
                return;
            }
            foreach (var d in days)
            {
                // 途中で設定か勤務表が変わったら、残りは古い盤面の答えになる＝やめる。
                if (!CtxMatches(ctx)) break;
                var row = control is null ? null : await Task.Run(() => RestCapTrial.TryDay(st, board, d, control, solver));
                if (seq != _restCapSeq) return;
                if (row is null) { _restCapResult = _restCapResult! with { Failed = true }; break; }
                _restCapResult = _restCapResult! with { Rows = _restCapResult.Rows.Append(row).ToList() };
                Ui.RestCapRev++;
            }
        }
        catch (Exception e)
        {
            LogOp("W", $"休の上限の試算 失敗: {e.GetType().Name}: {e.Message}");
            if (seq == _restCapSeq) _restCapResult = _restCapResult! with { Failed = true };
        }
        finally
        {
            if (seq == _restCapSeq) FinishRestCap();
        }
    }

    private void FinishRestCap()
    {
        if (_restCapResult is { } v)
        {
            _restCapResult = v with { Running = false };
            LogOp("I", $"休の上限の試算 終了 {v.Done}/{v.Total}日 " + (v.Unsettled ? "（設定を変えない解き直しで良くなった＝比べない）" : "") +
                string.Join(", ", v.Rows.Select(r => $"{r.Day + 1}日 {r.DropPercent}%・休{r.RestBefore}→{r.RestAfter}・必須{r.Hard}")));
        }
        Ui.RestCapBusy = false;
        Ui.RestCapRev++;
    }

    /// <summary>計算だけ止める。試し終えた日の結果は残す（正しさは読むときの照合が守る）。</summary>
    public void CancelRestCapTrial()
    {
        if (!Ui.RestCapBusy) return;
        _restCapCts?.Cancel();
        ++_restCapSeq;
        FinishRestCap();
    }

    public RestCapView? RestCapViewNow() => _restCapResult is { } v ? (CtxMatches(_restCapCtx) ? v : v with { Stale = true }) : null;
}
