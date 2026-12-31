using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// CP-SAT（OR-Tools）の入口（Kotlin <c>CpsatBridge</c>）。NuGet の <c>Google.OrTools</c> が Windows 用に持つネイティブは x64 だけ＝
/// ほかの CPU（arm64・x86）や DLL が欠けた配置では <see cref="Available"/>=false になり、作成は CP-SAT なしで動く。
/// </summary>
public static class CpsatBridge
{
    private static readonly Lazy<(bool Ok, string? Why)> Probe = new(() =>
    {
        try
        {
            var b = new CpBuilder();
            b.Minimize(b.NewBool());
            var r = CpRun.Solve(b.Proto, new CpRun.Params(1.0, 1, 1));
            return CpRun.HasSolution(r) ? (true, null) : (false, $"試しの問題が解けない（{r.Status}）");
        }
        catch (Exception e)
        {
            var root = e.GetBaseException();
            return (false, $"{root.GetType().Name}: {root.Message}");
        }
    });

    /// <summary>テスト用: 使えない環境として振る舞わせる。</summary>
    internal static volatile bool ForceUnavailable;

    public static bool Available => !ForceUnavailable && Probe.Value.Ok;

    /// <summary>使えない理由（使えるなら null）。ログ用。</summary>
    public static string? UnavailableReason => ForceUnavailable ? "試験のため止めている" : Probe.Value.Why;

    /// <summary>解き直し・救済に使うスレッド数（Kotlin と同じ 1〜4）。</summary>
    internal static int SolveThreads => Math.Clamp(Environment.ProcessorCount, 1, 4);

    /// <summary>別スレッドで解かせ、0.2 秒ごとに <paramref name="onWait"/> を呼びながら終わりを待つ。例外は null（作成は CP-SAT なしで続く）。</summary>
    internal static T? RunWaiting<T>(string name, Func<T> work, Action? onWait) where T : class
    {
        T? result = null;
        var th = new Thread(() => { try { result = work(); } catch (Exception) { } }) { IsBackground = true, Name = name };
        th.Start();
        while (!th.Join(200)) { try { onWait?.Invoke(); } catch (Exception) { } }   // 知らせの失敗でここを抜けない
        return result;
    }
}

/// <summary>
/// 作成と併走する CP-SAT の 1 回分（Kotlin <c>CpsatCoRun</c>）。<see cref="Start"/> で別スレッドに解かせ、<see cref="Poll"/> で最良と下限を読み、<see cref="Finish"/> で止めて結果を返す。
/// 下限 <c>WeightedBound</c> は fair 込みの下限＝チェッカーの WeightedScore 以下が常に成り立つ。
/// </summary>
internal sealed class CpsatCoRun
{
    /// <summary>Board は更新があるまで同じ参照。Hard・Weighted はモデルの値（fair を除く）。</summary>
    internal sealed record Snapshot(int[][]? Board, long Hard, long Weighted, long WeightedBound, long HardBound, bool HardProven);

    /// <summary>少ないワーカーでも下限を担う役（強い線形緩和 max_lp と下限を詰める core）を必ず入れる。3 本目以降は解を探す役。</summary>
    private static readonly string[] Roles = { "max_lp", "core", "default_lp", "quick_restart", "reduced_costs", "pseudo_costs", "no_lp", "lb_tree_search" };

    private readonly Problem _p;
    private readonly object _mu = new();
    private Snapshot _last = new(null, -1, -1, -1, -1, false);
    private volatile bool _stop;
    private Thread? _thread;

    public CpsatCoRun(Problem problem) { _p = problem; }

    /// <summary>直前の <see cref="Finish"/> で 10 秒待っても止まらなかったか（ログ用）。</summary>
    public bool Lingered { get; private set; }

    public void Start(int[][] hint, double maxSeconds, int workers, long seed)
    {
        var flat = CpsatSolver.Flatten(hint, _p.T);
        var o = new CpsatModel.Options { MaxSeconds = maxSeconds, Workers = workers, RandomSeed = seed, Stop = () => _stop, Subsolvers = Roles.Take(Math.Clamp(workers, 1, Roles.Length)).ToList() };
        _thread = new Thread(() =>
        {
            try
            {
                var r = CpsatSolver.Solve(_p, flat, o, Offer, RaiseBound, (_, bound, proven) => { lock (_mu) _last = _last with { HardBound = bound, HardProven = proven }; });
                if (r.Board is { } b) Offer(b, r.Hard, r.Weighted);
                RaiseBound(r.WeightedBound);
            }
            catch (Exception) { }   // 併走の失敗で作成を落とさない（下限・盤面が無いだけ）
        }) { IsBackground = true, Name = "magi-cpsat" };
        _thread.Start();
    }

    private void Offer(int[] board, long hard, long weighted)
    {
        lock (_mu)
            if (_last.Hard < 0 || hard < _last.Hard || (hard == _last.Hard && weighted < _last.Weighted))
                _last = _last with { Board = CpsatSolver.Unflatten(board, _p.S, _p.T), Hard = hard, Weighted = weighted };
    }

    private void RaiseBound(long bound) { lock (_mu) if (bound > _last.WeightedBound) _last = _last with { WeightedBound = bound }; }

    public Snapshot Poll() { lock (_mu) return _last; }

    public void RequestStop() => _stop = true;

    /// <summary>止めて待ち（10 秒まで）、最後の値を返す。</summary>
    public Snapshot Finish()
    {
        _stop = true;
        if (_thread is { } t) Lingered = !t.Join(10_000);
        return Poll();
    }

    /// <summary>盤面が CP-SAT の定義域（<see cref="CpsatModel"/> の選択肢と同じ規則）にあるか＝下限が当てはまるか。手動固定はその値・希望は希望か入力の値・
    /// ほかは置ける値か入力の値（どちらも無ければ休）。外れる例: 上限 0 の日に置いた最終段（<see cref="DayCapHardRelief"/>）。</summary>
    internal static bool InDomain(Problem p, int[][] input, int[][] board)
    {
        for (var i = 0; i < p.S; i++)
            for (var j = 0; j < p.T; j++)
            {
                int v = board[i][j], h = input[i][j];
                var real = h >= 0 && h < p.K;
                if (p.WishLocked(i, j))
                {
                    if (v != p.LockTo(i, j) && (p.Pinned(i, j) || v != h || !real)) return false;
                    continue;
                }
                if (v >= 0 && v < p.K && (v == h || p.MayPlaceAt(i, j, v))) continue;
                if (h < 0 && v == (p.RestIdx ?? -1) && !Enumerable.Range(0, p.K).Any(k => p.MayPlaceAt(i, j, k))) continue;
                return false;
            }
        return true;
    }

    /// <summary>ギャップ（実際の最良と下限の差の割合）。下限が無ければ null。</summary>
    internal static double? Gap(double bestWeighted, long bound) =>
        bound < 0 || bestWeighted <= 0.0 ? null : Math.Max(0.0, (bestWeighted - bound) / bestWeighted);
}

/// <summary>
/// 盤面の一部だけを自由にした小さい問題を CP-SAT で解いて差し替える解き直し（Kotlin <c>CpsatResolve</c>）。使うのは
/// 出来上がった盤面の磨き直し（<see cref="Polish"/>）と、［グループ内の回数をそろえる］（<see cref="Even"/> つきの <see cref="Run"/>）。
/// </summary>
internal static class CpsatResolve
{
    /// <summary>窓（職員数人×数日）に使う時間の割合（%）と、組の人数。</summary>
    private const int WindowPct = 50, CohortK = 3;

    /// <summary>Board＝最良の盤面（改善なしなら開始の盤面と同じ内容）、Parts＝解いた部分の数、Accepted＝採った数、Optimal＝最適まで解けた数。</summary>
    internal sealed record Outcome(int[][] Board, long Parts, long Accepted, long Optimal);

    /// <summary>Took＝新しい盤面を採ったか、Line＝操作ログの 1 行。</summary>
    internal sealed record Polished(int[][] Board, ViolationReport Report, bool Took, string Line);

    /// <summary>盤面 <paramref name="board"/> を <paramref name="capMs"/> まで解き直し、<see cref="Adoptable"/> のときだけ差し替える。<paramref name="input"/>＝希望の固定を見る元の盤面。
    /// 使えない環境・2 秒未満・違反なしは null。</summary>
    internal static Polished? Polish(MagiState state, Problem problem, int[][] input, int[][] board, ViolationReport report, long capMs, long seed,
        Func<bool> shouldStop, Action? onWait = null)
    {
        if (capMs < 2_000L || report.Total <= 0 || !CpsatBridge.Available) return null;
        var t0 = EngineClock.NowMs();
        var o = Run(problem, board, capMs / 1000.0, CpsatBridge.SolveThreads, seed, () => EngineClock.NowMs() >= t0 + capMs || shouldStop(), onWait: onWait);
        var cand = o is { Accepted: > 0 } ? o.Board : null;
        var rep = cand is null ? null : UnifiedViolationChecker.Check(state, cand);
        var took = cand is not null && Adoptable(problem, input, board, report, cand, rep!);
        var line = $"解いた部分 {o?.Parts ?? 0}（最適 {o?.Optimal ?? 0}）・採った {o?.Accepted ?? 0}・{EngineClock.NowMs() - t0}ms・" +
            (took ? $"重み {(long)report.WeightedScore}→{(long)rep!.WeightedScore}" : "本命のまま") +
            (cand is null ? "" : $"（候補 必須{rep!.Hard}・重み{(long)rep.WeightedScore}／本命 必須{report.Hard}・重み{(long)report.WeightedScore}" +
                $"・固定{Kt(problem.HoldsManualPins(cand))}・希望{Kt(problem.KeepsWishPins(input, cand))}・回数固定の後退{Kt(V6SearchOperators.ExactPinRegression(problem, board, cand))}）");
        return new Polished(took ? cand! : board, took ? rep! : report, took, line);
    }

    private static string Kt(bool b) => b ? "true" : "false";

    /// <summary>採ってよい盤面か: 採点で良く、手動固定と希望の固定を守り、禁止のセルへ新しく置かず、下限＝上限の回数固定を後退させない。</summary>
    internal static bool Adoptable(Problem p, int[][] input, int[][] board, ViolationReport report, int[][] cand, ViolationReport candReport) =>
        UnifiedViolationChecker.BetterReport(candReport, report) && p.HoldsManualPins(cand) && p.KeepsWishPins(input, cand) &&
        p.KeepsExtBan(board, cand) && !V6SearchOperators.ExactPinRegression(p, board, cand);

    /// <summary>偏り（fair）1 件を <paramref name="Points"/> 点と見て、<paramref name="Shifts"/>（K 個）の真のシフトの回数をそろえる。</summary>
    internal sealed record Even(int Points, bool[] Shifts);

    /// <summary>止める合図か持ち時間まで解き直す。<paramref name="even"/> があれば回数をそろえ、<paramref name="targetPoints"/> が正なら目安の回数との差・個人の合計の 1 件をその点と見て近づけ、<paramref name="days"/> があればその日×全員を 1 回だけ、どれも無ければ組と窓を解く。使えない環境・失敗は null。</summary>
    internal static Outcome? Run(Problem p, int[][] start, double maxSeconds, int threads, long seed, Func<bool> shouldStop, Even? even = null, (int Lo, int Hi)? days = null, Action? onWait = null, int targetPoints = 0)
    {
        if (maxSeconds <= 0.0 || !CpsatBridge.Available) return null;
        var flat = CpsatSolver.Flatten(start, p.T);
        var r = CpsatBridge.RunWaiting("magi-cpsat-resolve", () => even is not null
            ? CpsatSolver.Improve(p, flat, new CpsatSolver.ImproveOptions(maxSeconds, threads, seed, shouldStop) { EvenPoints = even.Points, EvenShifts = even.Shifts, KeepRangeOut = true })
            : targetPoints > 0
            ? CpsatSolver.Improve(p, flat, new CpsatSolver.ImproveOptions(maxSeconds, threads, seed, shouldStop) { TargetPoints = targetPoints, KeepRangeOut = true })
            : days is { } d ? CpsatSolver.SolveDays(p, flat, new CpsatSolver.ImproveOptions(maxSeconds, threads, seed, shouldStop), d.Lo, d.Hi)
            : CpsatSolver.PolishBoard(p, flat, new CpsatSolver.ImproveOptions(maxSeconds, threads, seed, shouldStop) { SubSeconds = 3.0, WideCohort = true }, CohortK, WindowPct), onWait);
        return r is null ? null : new Outcome(CpsatSolver.Unflatten(r.Board, p.S, p.T), r.Iters, r.Accepted, r.Optimal);
    }
}
