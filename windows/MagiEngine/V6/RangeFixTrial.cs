using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// 個人の下限割れ・上限超過を 1 件ずつ 1 回以上減らして組み直し、代わりに何が悪くなるかを出す（Kotlin <c>RangeFixTrial</c>）。計算だけ＝state・盤面・保存には書かない。
/// 作成では、減らすほうが点の悪いものが残る。残す・減らすは人が選ぶ（実測は Android 側 <c>tools/loop/results/range-fix-2026-12-31/</c>）。
/// </summary>
public static class RangeFixTrial
{
    public const long PerSpotMs = 10_000L;
    private const long Seed = 77L;

    /// <summary>外れている職員とシフト。Count＝今の回数、Bound＝超えた上限か割れた下限。</summary>
    public sealed record Spot(int Staff, int Shift, int Count, int Bound)
    {
        public bool Over => Count > Bound;
        public int Out => Math.Abs(Count - Bound);
    }

    /// <summary>減らした盤面。Count＝その人の新しい回数、Diff＝族ごとの件数の増減、Changed＝変わるマス。Before/After＝要調整の重み（必須の分を除く）。</summary>
    public sealed record Fix(int[][] Board, int Count, double Before, double After, IReadOnlyDictionary<string, int> Diff, int Changed)
    {
        /// <summary>減る必須違反の件数（0 以上）。</summary>
        public int HardDown => -Diff.Where(x => MirrorKeys.Hard.Contains(x.Key)).Sum(x => x.Value);
    }

    /// <summary>Fix が null＝減らし方が見つからなかった。</summary>
    public sealed record Row(Spot Spot, Fix? Fix);

    /// <summary>1 件を解いた結果。Board が null＝見つからなかった。</summary>
    public sealed record Solved(int[][]? Board);

    /// <summary>使えない環境・止めたときは null。</summary>
    public delegate Solved? Solver(Problem problem, int[][] board, Spot spot);

    public static IReadOnlyList<Spot> Spots(Problem p, int[][] board)
    {
        var spots = new List<Spot>();
        for (var i = 0; i < p.S; i++)
            for (var k = 0; k < p.K; k++)
            {
                var n = board[i].Count(x => x == k);
                int lo = p.RangeLo[i][k], hi = p.RangeHi[i][k];
                if (hi != int.MaxValue && n > hi) spots.Add(new Spot(i, k, n, hi));
                else if (lo != int.MinValue && p.CanDo(i, k) && n < lo) spots.Add(new Spot(i, k, n, lo));
            }
        return spots;
    }

    /// <summary>見つけた盤面は、必須を増やさず固定と希望を守り、その人の外れと全員の外れの合計がどちらも減ったものだけを採る。</summary>
    public static Row? TrySpot(MagiState state, Problem p, int[][] board, ViolationReport before, Spot spot, Solver solver)
    {
        if (solver(p, board, spot) is not { } solved) return null;
        if (solved.Board is not { } cand) return new Row(spot, null);
        var after = UnifiedViolationChecker.Check(state, cand);
        var left = Spots(p, cand).FirstOrDefault(s => s.Staff == spot.Staff && s.Shift == spot.Shift)?.Out ?? 0;
        var ok = after.Hard <= before.Hard && left < spot.Out && Total(after) < Total(before) && p.HoldsManualPins(cand) && p.KeepsWishPins(board, cand) &&
            p.KeepsExtBan(board, cand) && !V6SearchOperators.ExactPinRegression(p, board, cand);
        if (!ok) return new Row(spot, null);
        var diff = MirrorKeys.All.Select(f => (f, n: after.Breakdown.GetValueOrDefault(f) - before.Breakdown.GetValueOrDefault(f))).Where(x => x.n != 0).ToDictionary(x => x.f, x => x.n);
        return new Row(spot, new Fix(cand, cand[spot.Staff].Count(x => x == spot.Shift), Soft(before), Soft(after), diff, board.Select((r, i) => r.Where((x, j) => x != cand[i][j]).Count()).Sum()));
    }

    private static int Total(ViolationReport r) => r.Breakdown.GetValueOrDefault("low") + r.Breakdown.GetValueOrDefault("high");

    private static double Soft(ViolationReport r) => r.WeightedScore - MirrorKeys.Hard.Sum(f => r.Breakdown.GetValueOrDefault(f) * ObjectiveWeights.Of(f));

    /// <summary>CP-SAT で解く実体。</summary>
    public static Solver Cpsat(Func<bool> shouldStop) => (p, board, spot) =>
    {
        if (!CpsatBridge.Available) return null;
        var o = new CpsatModel.Options { MaxSeconds = PerSpotMs / 1000.0, Workers = CpsatBridge.SolveThreads, RandomSeed = Seed, Stop = shouldStop };
        var flat = CpsatSolver.RangeFix(p, CpsatSolver.Flatten(board, p.T), spot.Staff, spot.Shift, o);
        return shouldStop() ? null : new Solved(flat is null ? null : CpsatSolver.Unflatten(flat, p.S, p.T));
    };
}
