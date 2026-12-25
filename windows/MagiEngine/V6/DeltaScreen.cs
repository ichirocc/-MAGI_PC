using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// 研磨の候補を差分で採点する（Kotlin <c>DeltaScreen</c>。差分が主、全体計算＝チェッカーは採る盤面の確認だけ）。<see cref="DeltaEvaluator"/> を
/// 最後に見た盤面に付いていかせ、次の盤面とは違うセルだけを当てて比較キー（必須件数・WeightedScore・合計＝BetterReport と同じ 3 つ）を読む。
/// キーがチェッカーと一致することは <c>DeltaScreenTest</c> が見る。未割当（[0,K) の外）を含む盤面と不足量モードは対象外で、
/// <see cref="Key"/> は null（呼び出し側はチェッカーへ回す）。
/// </summary>
internal sealed class DeltaScreen
{
    private readonly Problem _p;
    private readonly DeltaEvaluator _de;
    private readonly int[][] _mirror;
    private bool _synced;

    public DeltaScreen(Problem p)
    {
        _p = p;
        _de = new DeltaEvaluator(p);
        _mirror = new int[p.S][];
        for (int i = 0; i < p.S; i++) _mirror[i] = new int[p.T];
    }

    /// <summary>false＝差分を使わず従来どおり全部チェッカーで（同じ結果になることをテストが照合する）。</summary>
    public static volatile bool Enabled = true;

    public long[]? Key(int[][] board)
    {
        if (!Enabled || _p.QuantitativeRangeEval || !InRange(board)) return null;
        if (!_synced)
        {
            _de.Reset(board);
            for (int i = 0; i < _p.S; i++) Array.Copy(board[i], _mirror[i], _p.T);
            _synced = true;
        }
        else
        {
            for (int i = 0; i < _p.S; i++)
            {
                int[] b = board[i], m = _mirror[i];
                for (int j = 0; j < _p.T; j++) if (b[j] != m[j]) { _de.Apply(i, j, b[j]); m[j] = b[j]; }
            }
        }
        return _de.ReportKey();
    }

    /// <summary><paramref name="board"/> が <paramref name="best"/> より良い（BetterReport の順）ときだけチェッカーの報告を返す。良くならなければ null（全体計算をしない）。</summary>
    public ViolationReport? CheckIfBetter(MagiState state, int[][] board, ViolationReport best)
    {
        var k = Key(board);
        if (k != null && !UnifiedViolationChecker.BetterReport(KeyReport(k), best)) return null;
        var rep = UnifiedViolationChecker.Check(state, board, _p.QuantitativeRangeEval);
        return k != null || UnifiedViolationChecker.BetterReport(rep, best) ? rep : null;
    }

    private bool InRange(int[][] s)
    {
        if (s.Length < _p.S) return false;
        for (int i = 0; i < _p.S; i++)
        {
            var row = s[i];
            if (row.Length < _p.T) return false;
            for (int j = 0; j < _p.T; j++) if ((uint)row[j] >= (uint)_p.K) return false;
        }
        return true;
    }

    private static readonly IReadOnlyDictionary<string, string> NoText = new Dictionary<string, string>();
    private static readonly IReadOnlyDictionary<string, int> NoCounts = new Dictionary<string, int>();

    /// <summary>比較キーだけを持つ報告（BetterReport・ReportComparer が読む 3 つ以外は空）。採る盤面は呼び出し側がチェッカーで確かめ直す。</summary>
    public static ViolationReport KeyReport(long[] k) => new(
        NoText, NoText, NoText, NoCounts, Total: (int)k[2], Hard: (int)k[0], Soft: 0, WeightedScore: k[1]);
}
