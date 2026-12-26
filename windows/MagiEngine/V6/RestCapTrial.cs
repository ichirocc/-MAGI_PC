using System.Globalization;
using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// 休の上限が 0 人の日を 1 日ずつ 1 人にして短く解き直し、良くなる日を探す（Kotlin <c>RestCapTrial</c>、Android Issue 575）。計算だけ＝state・盤面・保存には書かない。
/// 見分け方の実測は Android 側 <c>tools/loop/results/rest-cap-whatif-2026-12-25/</c>。
/// </summary>
public static class RestCapTrial
{
    public const long PerDayMs = 10_000L;
    /// <summary>設定を変えずに同じ時間解き直した結果（対照）より重みがこの割合以上減った日を「良くなる」と言う。実測: 効く日 12〜43%、効かない日 0〜6%。</summary>
    public const double ClearDrop = 0.10;
    private const long Seed = 77L;

    /// <summary>1 日分の結果。Drop＝対照に対する重みの減り（0〜1、増えたら負）。</summary>
    public sealed record Row(int Day, int RestBefore, int RestAfter, int HardControl, int Hard, double Drop)
    {
        public bool Helps => Hard < HardControl || (Hard == HardControl && Drop >= ClearDrop);
        public int DropPercent => (int)Math.Floor(Drop * 100 + 0.5);
    }

    public sealed record Solved(int[][] Board, ViolationReport Report);

    /// <summary>解き直し 1 回。使えない環境では null。</summary>
    public delegate Solved? Solver(MagiState state, Problem problem, int[][] board, ViolationReport before);

    /// <summary>休の上限人数が 0 で、人数 2 の値だけで 1 人に上げられる日。休が無い・人数 2 を使わない設定では空。</summary>
    public static IReadOnlyList<int> Days(MagiState state)
    {
        if (ScheduleUtil.RestShiftIndex(state) is not { } rest || !state.Use2Patterns) return Array.Empty<int>();
        var shift = state.Shifts[rest];
        return Enumerable.Range(0, state.DayCount).Where(j =>
            Need(state.NeedDay2.GetValueOrDefault($"{rest},{j}"), shift.Need2) == 0 && Need(state.NeedDay1.GetValueOrDefault($"{rest},{j}"), shift.Need1) <= 0).ToList();
    }

    private static int Need(string? dayValue, string def) => ToInt(dayValue) ?? ToInt(def) ?? -1;

    private static int? ToInt(string? s) =>
        int.TryParse(s?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) ? v : null;

    public static MagiState Raised(MagiState state, int day)
    {
        if (ScheduleUtil.RestShiftIndex(state) is not { } rest) return state;
        return state with { NeedDay2 = new Dictionary<string, string>(state.NeedDay2) { [$"{rest},{day}"] = "1" } };
    }

    /// <summary>対照＝今の設定のまま同じ時間だけ解き直した採点。</summary>
    public static ViolationReport? Control(MagiState state, int[][] board, Solver solver) =>
        solver(state, new Problem(state), board, UnifiedViolationChecker.Check(state, board))?.Report;

    /// <summary>設定を変えない解き直しだけではっきり良くなる勤務表か。真なら各日の差は「まだ途中」の分に埋もれて読めない（実測は Android history 3.727.184）。</summary>
    public static bool Unsettled(ViolationReport before, ViolationReport control) =>
        control.Hard < before.Hard ||
        (control.Hard == before.Hard && before.WeightedScore - control.WeightedScore >= ClearDrop * before.WeightedScore && before.WeightedScore > 0.0);

    public static Row? TryDay(MagiState state, int[][] board, int day, ViolationReport control, Solver solver)
    {
        if (ScheduleUtil.RestShiftIndex(state) is not { } rest) return null;
        var s2 = Raised(state, day);
        if (solver(s2, new Problem(s2), board, UnifiedViolationChecker.Check(s2, board)) is not { } r) return null;
        var drop = control.WeightedScore > 0.0 ? (control.WeightedScore - r.Report.WeightedScore) / control.WeightedScore : 0.0;
        return new Row(day, board.Count(x => x[day] == rest), r.Board.Count(x => x[day] == rest), control.Hard, r.Report.Hard, drop);
    }

    /// <summary>CP-SAT で解く実体。違反が 1 つも無い盤面はそのまま返す。</summary>
    public static Solver Cpsat(Func<bool> shouldStop) => (st, p, b, before) =>
        before.Total <= 0 ? new Solved(b, before)
        : CpsatResolve.Polish(st, p, b, b, before, PerDayMs, Seed, shouldStop) is { } r ? new Solved(r.Board, r.Report) : null;
}
