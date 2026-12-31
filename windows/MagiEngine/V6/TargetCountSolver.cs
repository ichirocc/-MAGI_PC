using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// 画面の［目安の回数に近づける］。目安の回数との差（apt）と個人の合計（c2）の 1 件を <see cref="Points"/> 点と見て、ほかの違反と一緒に CP-SAT で
/// 解き直す（一部ずつ、<see cref="CpsatSolver.Improve"/>）。必須の件数と、個人の下限・上限からの外れ量は増やさない。空きマスは埋める。
/// </summary>
public static class TargetCountSolver
{
    /// <summary>目安の回数との差・個人の合計の 1 件をこのボタンの中だけで見る点（利用者決定）。採点・作成の重みは変えない。</summary>
    public const int Points = 500;

    /// <summary>目安の回数との差の合計＋足りない個人の合計の件数。</summary>
    internal static long GapOf(ViolationReport r) => (long)r.Breakdown.GetValueOrDefault("apt") + r.Breakdown.GetValueOrDefault("c2");

    /// <summary>結果の SpreadBefore・SpreadAfter は <see cref="GapOf"/>、NoTarget は差が無い（目安の設定が無い場合も）＝CP-SAT を走らせていない。
    /// CP-SAT が使えない環境・作れない問題では null。</summary>
    public static GroupCountEqualizer.Evened? Solve(MagiState state, int[][] board, double maxSeconds, int threads, long seed = 1L, Func<bool>? shouldStop = null)
    {
        var p = ScheduleUtil.CachedProblem(state);
        var start = ScheduleUtil.NormalizeSchedule(board, p);
        var before = UnifiedViolationChecker.Check(state, start);
        var gap0 = GapOf(before);
        if (gap0 == 0) return new GroupCountEqualizer.Evened(start, before, before, 0, 0, 0, 0, NoTarget: true);
        var t0 = EngineClock.NowMs();
        if (CpsatResolve.Run(p, start, maxSeconds, threads, seed, shouldStop ?? (() => false), targetPoints: Points) is not { } o) return null;
        var after = UnifiedViolationChecker.Check(state, o.Board);
        var gap1 = GapOf(after);
        var ms = EngineClock.NowMs() - t0;
        return GroupCountEqualizer.EvenAdoptable(p, start, before, gap0, o.Board, after, gap1)
            ? new GroupCountEqualizer.Evened(o.Board, before, after, gap0, gap1, o.Accepted, ms)
            : new GroupCountEqualizer.Evened(start, before, before, gap0, gap0, 0, ms);
    }
}
