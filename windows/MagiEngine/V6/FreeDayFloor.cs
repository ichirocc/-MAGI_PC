using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// 「指定シフト以外の日」（freeDay）の不足が最少で何日残るかと、何がそれを決めているかを CP-SAT で求める（Kotlin <c>FreeDayFloor</c>）。計算だけ＝state・盤面・保存には書かない。
/// 最少は「必須違反を今より増やさず、固定した回数（下限＝上限）を今より目標から離さない」ときの値で、ほかの要調整は見ない。
/// </summary>
public static class FreeDayFloor
{
    public const double BaseSec = 30.0;
    public const double CauseSec = 5.0;

    public enum Kind { Need, Wish, Forbidden, FixedCount }

    public static readonly IReadOnlyList<Kind> Kinds = Enum.GetValues<Kind>();

    /// <summary>最少は Lo〜Hi 日。等しければ証明済み。</summary>
    public sealed record Span(int Lo, int Hi) { public bool Proven => Lo == Hi; }

    /// <summary>Kind を無かったことにしたときの最少（null＝時間内に分からなかった）。</summary>
    public sealed record Row(Kind Kind, Span? Span);

    public sealed record Answer(Span Span, int Hard);

    /// <summary>1 回分を解く。hardCap＝必須の件数の上限（負＝盤面の今の件数）。解けなければ null。</summary>
    public delegate Answer? Solver(MagiState state, int[][] board, int hardCap, bool fixedCounts, double seconds);

    public static int Now(MagiState state, int[][] board) => UnifiedViolationChecker.Check(state, board).Breakdown.GetValueOrDefault("freeDay");

    /// <summary>kind の条件を外した設定（<see cref="Kind.FixedCount"/> だけは設定でなく解き方で外す）。その条件が登録されていなければ null。</summary>
    public static MagiState? Without(MagiState state, Kind kind) => kind switch
    {
        Kind.Need => state.NeedDay1.Count == 0 && state.NeedDay2.Count == 0 && state.Shifts.All(s => string.IsNullOrWhiteSpace(s.Need1) && string.IsNullOrWhiteSpace(s.Need2)) ? null
            : state with { Shifts = state.Shifts.Select(s => s with { Need1 = "", Need2 = "" }).ToArray(), NeedDay1 = new Dictionary<string, string>(), NeedDay2 = new Dictionary<string, string>() },
        Kind.Wish => state.Wishes.Count == 0 && (state.ExtWishes?.Count ?? 0) == 0 ? null : state with { Wishes = new Dictionary<string, int>(), ExtWishes = Array.Empty<ExtWish>() },
        Kind.Forbidden => state.Cons3n.Count == 0 && (state.Cons3w?.Count ?? 0) == 0 ? null : state with { Cons3n = Array.Empty<C3Row>(), Cons3w = Array.Empty<C3wRow>() },
        _ => state.StaffRange.Values.Any(r => !string.IsNullOrWhiteSpace(r.Lo) && r.Lo.Trim() == r.Hi.Trim()) ? state : null,
    };

    public static Answer? Base(MagiState state, int[][] board, Solver solver) => solver(state, board, -1, true, BaseSec);

    /// <summary>理由 1 つ分。登録が無い条件は null＝行を出さない。</summary>
    public static Row? Cause(MagiState state, int[][] board, Answer bas, Kind kind, Solver solver) =>
        Without(state, kind) is { } st ? new Row(kind, solver(st, board, bas.Hard, kind != Kind.FixedCount, CauseSec)?.Span) : null;

    /// <summary>CP-SAT で解く。使えない PC では null。</summary>
    public static Solver Cpsat(Func<bool> shouldStop) => (st, board, hardCap, fixedCounts, seconds) =>
    {
        if (!CpsatBridge.Available || shouldStop()) return null;
        var p = new Problem(st);
        return CpsatSolver.FreeDayFloor(p, CpsatSolver.Flatten(board, p.T), hardCap, fixedCounts,
            new CpsatModel.Options { MaxSeconds = seconds, Workers = CpsatBridge.SolveThreads, Stop = shouldStop });
    };
}
