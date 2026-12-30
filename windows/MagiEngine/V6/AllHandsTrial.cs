using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// 「全員がそろう日」がそろわない期間を 1 つずつそろえて組み直し、代わりに何が悪くなるかを出す（Kotlin <c>AllHandsTrial</c>）。計算だけ＝state・盤面・保存には書かない。
/// 作成では、そろえるほうが点が悪い期間は残る。残す・そろえるは人が選ぶ（実測は Android 側 <c>tools/loop/results/allhands-cpsat-2026-12-30/</c>）。
/// </summary>
public static class AllHandsTrial
{
    public const long PerGapMs = 10_000L;
    private const long Seed = 77L;

    /// <summary>そろわない期間。Rule＝<c>Problem.ConsAllHands</c> の行、Win＝その行の窓（0 始まり）、From〜To＝日（両端を含む）、Short＝足りない日数。</summary>
    public sealed record Gap(int Rule, int Win, int Group, int From, int To, int Short);

    /// <summary>そろえた盤面。Days＝そろう日、Diff＝族ごとの件数の増減、Changed＝変わるマス。Before/After＝要調整の重み（必須の分を除く）。</summary>
    public sealed record Fix(int[][] Board, IReadOnlyList<int> Days, int ShortAfter, double Before, double After, IReadOnlyDictionary<string, int> Diff, int Changed);

    /// <summary>Fix が null＝そろえ方が見つからなかった。</summary>
    public sealed record Row(Gap Gap, Fix? Fix);

    /// <summary>1 つの期間を解いた結果。Board が null＝見つからなかった。</summary>
    public sealed record Solved(int[][]? Board);

    /// <summary>使えない環境・止めたときは null。</summary>
    public delegate Solved? Solver(Problem problem, int[][] board, Gap gap);

    public static IReadOnlyList<Gap> Gaps(Problem p, int[][] board)
    {
        var gaps = new List<Gap>();
        for (var r = 0; r < p.ConsAllHands.Count; r++)
        {
            var c = p.ConsAllHands[r];
            if (p.GroupMembers[c.GroupIdx].Length == 0) continue;
            for (var w = 0; w < c.Wins.Length / 3; w++)
            {
                var lack = c.Wins[w * 3 + 2] - FullDays(p, board, r, w).Count;
                if (lack > 0) gaps.Add(new Gap(r, w, c.GroupIdx, c.Wins[w * 3], c.Wins[w * 3 + 1], lack));
            }
        }
        return gaps;
    }

    private static List<int> FullDays(Problem p, int[][] board, int rule, int win)
    {
        var c = p.ConsAllHands[rule];
        int a = c.Wins[win * 3], b = c.Wins[win * 3 + 1];
        return Enumerable.Range(a, b - a + 1).Where(j => AllHandsRule.AllIn(board, p.GroupMembers[c.GroupIdx], c, j)).ToList();
    }

    /// <summary>見つけた盤面は、必須を増やさず固定と希望を守り、その期間の不足が減ったものだけを採る。</summary>
    public static Row? TryGap(MagiState state, Problem p, int[][] board, ViolationReport before, Gap gap, Solver solver)
    {
        if (solver(p, board, gap) is not { } solved) return null;
        if (solved.Board is not { } cand) return new Row(gap, null);
        var after = UnifiedViolationChecker.Check(state, cand);
        var days = FullDays(p, cand, gap.Rule, gap.Win);
        var lack = Math.Max(0, p.ConsAllHands[gap.Rule].Wins[gap.Win * 3 + 2] - days.Count);
        var ok = after.Hard <= before.Hard && lack < gap.Short && p.HoldsManualPins(cand) && p.KeepsWishPins(board, cand) &&
            p.KeepsExtBan(board, cand) && !V6SearchOperators.ExactPinRegression(p, board, cand);
        if (!ok) return new Row(gap, null);
        var diff = MirrorKeys.All.Select(f => (f, n: after.Breakdown.GetValueOrDefault(f) - before.Breakdown.GetValueOrDefault(f))).Where(x => x.n != 0).ToDictionary(x => x.f, x => x.n);
        return new Row(gap, new Fix(cand, days, lack, Soft(before), Soft(after), diff, board.Select((r, i) => r.Where((x, j) => x != cand[i][j]).Count()).Sum()));
    }

    private static double Soft(ViolationReport r) => r.WeightedScore - MirrorKeys.Hard.Sum(f => r.Breakdown.GetValueOrDefault(f) * ObjectiveWeights.Of(f));

    /// <summary>CP-SAT で解く実体。</summary>
    public static Solver Cpsat(Func<bool> shouldStop) => (p, board, gap) =>
    {
        if (!CpsatBridge.Available) return null;
        var o = new CpsatModel.Options { MaxSeconds = PerGapMs / 1000.0, Workers = CpsatBridge.SolveThreads, RandomSeed = Seed, Stop = shouldStop };
        var flat = CpsatSolver.AllHandsWeek(p, CpsatSolver.Flatten(board, p.T), gap.Rule, gap.Win, o);
        return shouldStop() ? null : new Solved(flat is null ? null : CpsatSolver.Unflatten(flat, p.S, p.T));
    };
}
