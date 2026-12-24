using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// [Android 3.727.95] 上限 0 の日を守るせいで残る必須違反を、その日に置いて減らす最終段（Kotlin <c>DayCapHardRelief</c> の写し）。
/// 上限 0 の日のセルを 1 つその値へ変える手と、そのセルの元の値を同じ日の別の職員へ渡す手を試し、必須の件数が減るときだけ採る。
/// 回数固定（下限＝上限）は必須より優先する（Android 3.727.170、利用者「回数の固定を優先で」）: 救済の前より目標から離れる手は採らず、<see cref="Result.PinHold"/> で知らせる。
/// 1〜2 セルの手で減らない盤面は <see cref="ApplyCpsat"/> が CP-SAT で解く（必須の件数 → 上限 0 の日に置く数 → 変えるセルの数、の順に最小。ほかの違反は
/// 見ない＝あとで <see cref="CpsatResolve.Polish"/> が磨き直す）。CP-SAT が使えない環境では何もしない。
/// </summary>
public static class DayCapHardRelief
{
    /// <summary>LeastHard・LeastPlaced＝CP-SAT が「必須はこれより減らない」「置く数が最少」を証明した（時間切れ・使えない環境では false）。PinHold・PinBlocks＝返す盤面から必須を減らせるのに、回数固定が崩れるので採らなかった手（必須がいちばん減る 1 つと、固定ごとの数）。</summary>
    public sealed record Result(int[][] Schedule, ViolationReport Report, List<(int I, int J, int K)> Placed, PinHold? PinHold = null, PinBlockAttribution? PinBlocks = null, bool LeastPlaced = false, bool LeastHard = false);

    /// <summary>回数固定を優先して採らなかった手: Place（「名前 12/30(水)=休」、同じ日の別の職員も変えるなら「・」で続ける）と置けば必須は HardIf 件まで減るが、
    /// Pins の回数が固定から離れる。</summary>
    public sealed record PinHold(int HardIf, string Place, IReadOnlyList<PinNeed> Pins);

    /// <summary>Name（「名前さんの休」）は Fixed 回に固定。<see cref="PinHold.Place"/> の手では Needed 回になる。</summary>
    public sealed record PinNeed(int Staff, int Shift, string Name, int Fixed, int Needed);

    /// <summary>1〜2 セルの手。回数固定は <paramref name="pinBase"/>（救済の前の盤面。null は <paramref name="schedule"/>）より目標から離さない＝CP-SAT のあとでもう一度呼ぶときも同じ基準で比べる。</summary>
    public static Result Apply(MagiState state, int[][] schedule, ViolationReport report, long deadlineMs, Func<long>? now = null, int[][]? pinBase = null)
    {
        pinBase ??= schedule;
        now ??= EngineClock.NowMs;
        var p = ScheduleUtil.CachedProblem(state);
        var caps = p.DayCapZero;
        if (report.Hard <= 0 || caps is null) return new Result(schedule, report, new());
        var cur = schedule.Copy2D();
        var best = report;
        var placed = new List<(int I, int J, int K)>();
        // いまの盤面から始めた 1 巡の記録（手を採ると盤面が変わるので捨てる）。
        PinHold? hold = null; var blocks = new PinBlockAttribution();
        bool Free(int i, int j) => !p.WishLocked(i, j) && !p.Pinned(i, j);
        while (best.Hard > 0 && now() < deadlineMs)
        {
            (int[][] Sched, ViolationReport Rep)? pick = null;
            (int I, int J, int K) pickCell = default;
            for (var j = 0; j < p.T; j++)
                for (var i = 0; i < p.S; i++)
                {
                    if (now() >= deadlineMs || !Free(i, j)) continue;
                    var old = cur[i][j];
                    foreach (var k in p.AllowedShiftsForStaff(i))
                    {
                        if (k == old || !caps[j * p.K + k] || p.ExtWishBanned(i, j, k)) continue;
                        var tries = new List<int[][]>();
                        var one = cur.Copy2D(); one[i][j] = k; tries.Add(one);
                        for (var i2 = 0; i2 < p.S; i2++)
                        {
                            if (i2 == i || !Free(i2, j) || cur[i2][j] == old || !p.MayPlaceAt(i2, j, old)) continue;
                            var two = cur.Copy2D(); two[i][j] = k; two[i2][j] = old; tries.Add(two);
                        }
                        foreach (var cand in tries)
                        {
                            var r = UnifiedViolationChecker.Check(state, cand);
                            if (r.Hard >= best.Hard) continue;
                            if (V6SearchOperators.ExactPinRegression(p, pinBase, cand))
                            {
                                blocks.Record(p, pinBase, cand);
                                var pins = V6SearchOperators.ExactPinOffenders(p, pinBase, cand);
                                if (hold is null || r.Hard < hold.HardIf || (r.Hard == hold.HardIf && pins.Count < hold.Pins.Count))
                                {
                                    var moved = new List<(int I, int J, int K)> { (i, j, k) };
                                    for (var x = 0; x < p.S; x++) if (x != i && cand[x][j] != cur[x][j]) moved.Add((x, j, cand[x][j]));
                                    hold = new PinHold(r.Hard, string.Join("・", moved.Select(c => CellText(state, c))), pins.Select(o => NeedOf(state, p, o[0], o[1], cand)).ToList());
                                }
                            }
                            else if (pick is null || UnifiedViolationChecker.BetterReport(r, pick.Value.Rep)) { pick = (cand, r); pickCell = (i, j, k); }
                        }
                    }
                }
            if (pick is null) break;
            cur = pick.Value.Sched; best = pick.Value.Rep; placed.Add(pickCell);
            hold = null; blocks = new PinBlockAttribution();
        }
        return new Result(cur, best, placed, hold, blocks.IsEmpty ? null : blocks);
    }

    /// <summary>
    /// 上限 0 の日に在る勤務のうち、必須違反を増やさずに外せるものを 1 つずつ別のシフトへ変える（Kotlin <c>trim</c>。いちばん良い手から。回数固定は離さない）。
    /// 元の表を使うときに、必須違反を防ぐ分だけを残すため（2026-12-25 利用者「必須違反を防ぐ分だけにする」）。
    /// </summary>
    internal static (int[][] Schedule, ViolationReport Report) Trim(MagiState state, int[][] schedule, ViolationReport report)
    {
        var p = ScheduleUtil.CachedProblem(state);
        var cur = schedule.Copy2D();
        var rep = report;
        while (true)
        {
            (int[][] Sched, ViolationReport Rep)? pick = null;
            foreach (var (i, j) in p.CapZeroCells(cur))
            {
                if (!p.DayCapBanned(i, j, cur[i][j])) continue;
                foreach (var k in p.AllowedShiftsForStaff(i))
                {
                    if (!p.MayPlaceAt(i, j, k)) continue;
                    var cand = cur.Copy2D(); cand[i][j] = k;
                    var r = UnifiedViolationChecker.Check(state, cand);
                    if (r.Hard > rep.Hard || V6SearchOperators.ExactPinRegression(p, schedule, cand)) continue;
                    if (pick is null || UnifiedViolationChecker.BetterReport(r, pick.Value.Rep)) pick = (cand, r);
                }
            }
            if (pick is not { } got) return (cur, rep);
            cur = got.Sched; rep = got.Rep;
        }
    }

    /// <summary>救済で必須が減る盤面か（<see cref="Apply"/> を 1 秒・<see cref="ApplyCpsat"/> を 4 秒まで試すだけ。盤面は変えない）。</summary>
    internal static bool Lowers(MagiState state, int[][] schedule, ViolationReport report, long seed, Func<bool> shouldStop) =>
        report.Hard > 0 && ScheduleUtil.CachedProblem(state).DayCapZero is not null &&
        (Apply(state, schedule, report, EngineClock.NowMs() + 1_000L).Report.Hard < report.Hard ||
         ApplyCpsat(state, schedule, report, 6.0, CpsatBridge.SolveThreads, seed, shouldStop).Report.Hard < report.Hard);

    /// <summary>CP-SAT の救済（Kotlin <c>applyCpsat</c>）。必須が減り、手動固定・希望固定・拡張希望の禁止・回数固定を守る盤面だけ採る（Placed は上限 0 の日に新しく置いたセル）。
    /// <paramref name="onWait"/> は解いている間 200 ms ごとに呼ぶ（画面の経過時間を進めるため）。</summary>
    internal static Result ApplyCpsat(MagiState state, int[][] schedule, ViolationReport report, double maxSeconds, int workers, long seed, Func<bool> shouldStop, Action? onWait = null)
    {
        var none = new Result(schedule, report, new());
        var p = ScheduleUtil.CachedProblem(state);
        if (report.Hard <= 0 || p.DayCapZero is null || maxSeconds < 1.0 || shouldStop() || !CpsatBridge.Available) return none;
        var r = CpsatBridge.RunWaiting("magi-cpsat-relief", () => CpsatSolver.DayCapRelief(p, CpsatSolver.Flatten(schedule, p.T), report.Hard,
            new CpsatModel.Options { MaxSeconds = maxSeconds, Workers = workers, RandomSeed = seed, Stop = shouldStop }), onWait);
        if (r is null) return none;
        if (r.Board is null) return none with { LeastHard = r.HardProven };
        var cand = CpsatSolver.Unflatten(r.Board, p.S, p.T);
        if (!p.HoldsManualPins(cand) || !p.KeepsWishPins(schedule, cand) || !p.KeepsExtWishBan(schedule, cand) || V6SearchOperators.ExactPinRegression(p, schedule, cand)) return none;
        var rep = UnifiedViolationChecker.Check(state, cand);
        if (rep.Hard >= report.Hard) return none;
        var placed = new List<(int I, int J, int K)>();
        for (var i = 0; i < p.S; i++)
            for (var j = 0; j < p.T; j++)
                if (cand[i][j] != schedule[i][j] && p.DayCapBanned(i, j, cand[i][j])) placed.Add((i, j, cand[i][j]));
        return new Result(cand, rep, placed, LeastPlaced: r.CapProven, LeastHard: r.HardProven);
    }

    private static string CellText(MagiState state, (int I, int J, int K) c) =>
        $"{(c.I < state.StaffList.Count ? state.StaffList[c.I].Name : c.I.ToString())} {V6PortAnalyzer.DayLabel(state.StartDate, c.J)}={(c.K < state.Shifts.Count ? state.Shifts[c.K].Kigou : c.K.ToString())}";

    private static PinNeed NeedOf(MagiState state, Problem p, int i, int k, int[][] cand) =>
        new(i, k, $"{(i < state.StaffList.Count ? state.StaffList[i].Name : i.ToString())}さんの{(k < state.Shifts.Count ? state.Shifts[k].Kigou : k.ToString())}",
            p.RangeLo[i][k], cand[i].Count(x => x == k));

    /// <summary>回数固定を優先して必須を残した 1 行（Kotlin <c>pinHoldLine</c>）。</summary>
    public static string PinHoldLine(int hard, PinHold h) =>
        $"回数固定（下限＝上限）を優先して置かなかった: {h.Place} なら必須 {hard}→{h.HardIf} だが、" +
        string.Join("・", h.Pins.Select(n => $"{n.Name}が {n.Needed}回（固定 {n.Fixed}回）")) + "になる。必須を減らすなら、この固定をゆるめる";

    /// <summary>
    /// 救済の 1 行（Kotlin <c>logLine</c>、必須が減らなければ null）。置いたセルは救済の前 <paramref name="before"/> と最後 <paramref name="after"/> の盤面の差から拾う。
    /// 上限 0 の日に新しく置かずに減ったときも、減った事実と変えたセルの数を出す。救済の前から上限 0 の日に在るセル（前の回の救済・あとから上限 0 にした日）は数だけ添える。
    /// 逃げ先の無い日も置いたことに変わりはない＝上限 0 の表 <see cref="Problem.DayCapZero"/> で見る（希望・手動固定でそうなるセルは除く）。
    /// </summary>
    public static string? LogLine(MagiState state, int[][] before, int hardBefore, int[][] after, int hardAfter, bool leastPlaced = true, bool leastHard = true)
    {
        if (hardAfter >= hardBefore) return null;
        var p = ScheduleUtil.CachedProblem(state);
        int changed = 0, already = 0; var placed = new List<(int I, int J, int K)>();
        for (var i = 0; i < p.S; i++)
            for (var j = 0; j < p.T; j++)
            {
                var k = after[i][j]; var moved = k != before[i][j];
                if (moved) changed++;
                if (k < 0 || k >= p.K || p.DayCapZero?[j * p.K + k] != true || p.Wish[i][j] == k || p.Pin[i][j] == k) continue;
                if (moved) placed.Add((i, j, k)); else already++;
            }
        var tail = $"（必須 {hardBefore}→{hardAfter}・変えたセル {changed}{(already > 0 ? $"・前から上限 0 の日に在るセル {already}" : "")}";
        static string Unsure(params string?[] of)
        {
            var what = of.Where(x => x is not null).ToList();
            return what.Count == 0 ? "" : $"。{string.Join("も", what)}{(what.Count > 1 ? "も" : "は")}最少とは限らない";
        }
        var hard = leastHard ? null : "必須";
        return placed.Count == 0 ? $"必須違反を減らした。上限 0 の日に新しく置いたセルは無い{tail}{Unsure(hard)}）"
            : "必須違反を避けるため、上限 0 の日に置いた: " + string.Join("、", placed.Select(c => CellText(state, c))) +
              $"{tail}。上限 0 の日の人員過剰として数える{Unsure(hard, leastPlaced ? null : "置いた数")}）";
    }
}
