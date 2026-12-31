using System.Diagnostics;
using Google.OrTools.Sat;
using Options = MagiEngine.V6.CpsatModel.Options;

namespace MagiEngine.V6;

/// <summary>
/// CP-SAT の解き方（C++ <c>magi_cpsat</c> の <c>solve</c>・<c>dayCapRelief</c>・<c>improve</c>・<c>polishBoard</c> の写し。設計は Android の <c>docs/cpsat_formal.md</c>）。
/// 乱数の引き方（部分の選び方）だけは C++ の <c>mt19937_64</c> と違う＝同じ種でも Android と同じ部分は引かない。採否の規則・部分の種類と大きさは同じ。
/// </summary>
internal static class CpsatSolver
{
    /// <summary>第 1 段（必須の最少化）の持ち時間の上限（秒）。</summary>
    private const double Phase1MaxSeconds = 6.0;

    internal static int[] Flatten(int[][] b, int t)
    {
        var f = new int[b.Length * t];
        for (var i = 0; i < b.Length; i++) Array.Copy(b[i], 0, f, i * t, t);
        return f;
    }

    internal static int[][] Unflatten(int[] f, int s, int t)
    {
        var b = new int[s][];
        for (var i = 0; i < s; i++) b[i] = f.AsSpan(i * t, t).ToArray();
        return b;
    }

    private static CpRun.Params Prm(Options o, double seconds) => new(seconds, o.Workers, o.RandomSeed, Linearization: 2, Subsolvers: o.Subsolvers);

    private static Func<int, long> ValueOf(CpSolverResponse r) => v => r.Solution[v];

    /// <summary>
    /// マスの値だけのヒントを、補助変数を含む全変数のヒントへ広げる。マスだけのヒントは「不完全」と扱われ、CP-SAT は渡した盤面から始めない。
    /// 盤面が条件を満たさない・時間内に解けないときは false（ヒントは元のまま）。
    /// </summary>
    internal static bool CompleteHint(CpModelProto proto, Options o, double seconds)
    {
        if (proto.SolutionHint is not { Vars.Count: > 0 }) return false;
        var r = CpRun.Solve(proto, new CpRun.Params(seconds, 1, o.RandomSeed, FixToHint: true), o.Stop);
        if (!CpRun.HasSolution(r)) return false;
        var h = new PartialVariableAssignment();
        for (var v = 0; v < proto.Variables.Count; v++) { h.Vars.Add(v); h.Values.Add(r.Solution[v]); }
        proto.SolutionHint = h;
        return true;
    }

    internal sealed class SolveResult
    {
        public long Hard = -1, Weighted = -1, HardBound = -1, WeightedBound = -1;
        public bool HardProven;
        public int[]? Board;
    }

    /// <summary>
    /// 2 段で解く: ①必須の件数を最小 ②その件数以下で重み付き＋fair を最小（採否＝必須の件数 → 重み と同じ順）。
    /// <paramref name="onHard"/>（件数・下限・証明済みか）は①の後、<paramref name="onBound"/>（重みの下限）と
    /// <paramref name="onSolution"/>（盤面・必須の件数・fair を除く重み）は②の途中でネイティブのスレッドから呼ばれる。
    /// </summary>
    internal static SolveResult Solve(Problem p, int[]? hint, Options opt, Action<int[], long, long>? onSolution = null, Action<long>? onBound = null, Action<long, long, bool>? onHard = null)
    {
        var res = new SolveResult();
        var sw = Stopwatch.StartNew();
        var hardCap = opt.HardCap;
        if (hardCap < 0)
        {
            // 必須を持つ族だけで組む: 必須の件数はこの 3 つだけで決まり、重みの族の補助変数が無いぶん証明が速い（Android 3.727.158）。
            var m1 = new CpsatModel(p).Build(hint, opt with { Families = opt.Families & CpsatModel.Fam.HardOnly });
            m1.Cp.Minimize(m1.HardCount);
            var r1 = CpRun.Solve(m1.Cp.Proto, Prm(opt, Math.Min(opt.MaxSeconds * 0.3, Phase1MaxSeconds)), opt.Stop);
            if (!CpRun.HasSolution(r1)) return res;
            res.HardBound = (long)Math.Round(r1.BestObjectiveBound);
            res.Hard = (long)Math.Round(r1.ObjectiveValue);
            res.HardProven = r1.Status == CpSolverStatus.Optimal;
            hardCap = res.Hard;
            res.Board = m1.BoardFrom(ValueOf(r1));
            onHard?.Invoke(res.Hard, res.HardBound, res.HardProven);
        }
        var m = new CpsatModel(p).Build(hint ?? res.Board, opt);
        m.Cp.Le(m.HardCount, hardCap);
        m.Cp.Minimize(m.Objective);
        double Left() => Math.Max(0.05, opt.MaxSeconds - sw.Elapsed.TotalSeconds);
        if (m.FullyHinted) CompleteHint(m.Cp.Proto, opt, Math.Min(2.0, Left() * 0.1));
        var n = m.Cp.Proto.Variables.Count;
        var r = CpRun.Solve(m.Cp.Proto, Prm(opt, Left()), opt.Stop,
            onSolution is null ? null : value =>
            {
                var sol = new long[n];
                for (var v = 0; v < n; v++) sol[v] = value(v);
                onSolution(m.BoardFrom(v => sol[v]), m.HardCount.Eval(sol), m.Weighted.Eval(sol));
            },
            onBound is null ? null : b => onBound((long)Math.Ceiling(b - 1e-6)));
        if (CpRun.HasSolution(r))
        {
            res.Board = m.BoardFrom(ValueOf(r));
            res.Weighted = m.Weighted.Eval(r.Solution);
            res.WeightedBound = (long)Math.Round(r.BestObjectiveBound);
            res.Hard = m.HardCount.Eval(r.Solution);
        }
        return res;
    }

    /// <summary>上限 0 の日の救済の結果。Board＝必須が減った盤面（減らなければ null）、HardProven＝必須が最少と証明（Board が無ければ「もう減らない」の証明）、CapProven＝置いた数が最少と証明。</summary>
    internal sealed class ReliefResult { public int[]? Board; public long Hard = -1, CapPlaced = -1, Moved = -1; public bool HardProven, CapProven; }

    /// <summary>
    /// 上限 0 の日を守るせいで残る必須違反を、その日に置いて減らす（C++ <c>dayCapRelief</c>）。日の上限 0 のセルも選択肢に入れ、
    /// ①必須の件数 ②その件数で上限 0 の日に置く数 ③入力から変えるセルの数、の順に最小にする。どの段も前の段までの値を増やさない。
    /// 回数固定（下限＝上限）は入力より目標から離さない。必須を持つ族だけのモデル＝ほかの違反は見ない（呼び出し側が <see cref="PolishBoard"/> で磨き直す）。
    /// </summary>
    internal static ReliefResult DayCapRelief(Problem p, int[] input, long inputHard, Options bas)
    {
        var res = new ReliefResult();
        var opt = bas with { AllowDayCap = true, CapBase = input, KeepInputValues = true, HardCap = -1, Families = CpsatModel.Fam.HardOnly };
        var noFewer = false;   // 最適まで解いても、必須が減らなかった
        CpSolverStatus Run(int[] hint, double seconds, Action<CpsatModel> shape)
        {
            if (seconds < 0.2 || bas.Stop?.Invoke() == true) return CpSolverStatus.Unknown;
            var m = new CpsatModel(p).Build(hint, opt);
            var (mn, mx) = PinWindow(p, input);
            for (var c = 0; c < mn.Length; c++)
                if (mn[c] >= 0) { m.Cp.Ge(m.CountOf(c / p.K, c % p.K), mn[c]); m.Cp.Le(m.CountOf(c / p.K, c % p.K), mx[c]); }
            shape(m);
            var r = CpRun.Solve(m.Cp.Proto, Prm(opt, seconds), bas.Stop);
            if (!CpRun.HasSolution(r)) return r.Status;
            var h = m.HardCount.Eval(r.Solution);
            if (h >= inputHard || (res.Hard >= 0 && h > res.Hard)) { noFewer = r.Status == CpSolverStatus.Optimal; return CpSolverStatus.Unknown; }
            res.Board = m.BoardFrom(ValueOf(r)); res.Hard = h;
            res.CapPlaced = m.CapPlaced.Eval(r.Solution); res.Moved = m.Moved.Eval(r.Solution);
            return r.Status;
        }
        var s1 = Run(input, Math.Min(bas.MaxSeconds * 0.3, 6.0), m => m.Cp.Minimize(m.HardCount));
        res.HardProven = s1 == CpSolverStatus.Optimal || noFewer;
        if (res.Board is null) return res;
        void Keep(CpsatModel m) { m.Cp.Le(m.HardCount, res.Hard); m.Cp.Le(m.CapPlaced, res.CapPlaced); }
        var next = Math.Min(bas.MaxSeconds * 0.15, 3.0);
        res.CapProven = Run(res.Board, next, m => { Keep(m); m.Cp.Minimize(m.CapPlaced); }) == CpSolverStatus.Optimal;
        Run(res.Board, next, m => { Keep(m); m.Cp.Le(m.Moved, res.Moved); m.Cp.Minimize(m.Moved); });
        return res;
    }

    /// <summary>
    /// 指定シフト以外の日の不足日数の最少（C++ <c>freeDayFloor</c>）。必須の件数を hardCap 以下に保ち、ほかの SOFT は見ない。hardCap &lt; 0 は盤面 board の必須の件数。
    /// fixedCounts＝固定した回数（下限＝上限）を board より目標から離さない。
    /// </summary>
    internal static FreeDayFloor.Answer? FreeDayFloor(Problem p, int[] board, int hardCap, bool fixedCounts, Options bas)
    {
        var sw = Stopwatch.StartNew();
        var hard = hardCap >= 0 ? hardCap : ScoreOf(p, board).Hard;
        var opt = bas with { Families = CpsatModel.Fam.HardOnly | CpsatModel.Fam.FreeDay };
        if (fixedCounts) { var (mn, mx) = PinWindow(p, board); opt = opt with { CountMin = mn, CountMax = mx }; }
        var m = new CpsatModel(p).Build(board, opt);
        m.Cp.Le(m.HardCount, hard);
        m.Cp.Minimize(m.FreeDayShort);
        CompleteHint(m.Cp.Proto, opt, Math.Min(2.0, opt.MaxSeconds));
        var left = opt.MaxSeconds - sw.Elapsed.TotalSeconds;
        if (left <= 0.05) return null;
        var r = CpRun.Solve(m.Cp.Proto, Prm(opt, left), opt.Stop);
        if (!CpRun.HasSolution(r)) return null;
        var hi = (int)m.FreeDayShort.Eval(r.Solution);
        return new(new(r.Status == CpSolverStatus.Optimal ? hi : (int)Math.Max(0, Math.Ceiling(r.BestObjectiveBound - 1e-6)), hi), hard);
    }

    // ---- 一部だけ解き直す ----

    internal readonly record struct Score(int Hard, double W)
    {
        public bool Better(Score o) => Hard != o.Hard ? Hard < o.Hard : W < o.W;
    }

    /// <summary>採点。<paramref name="targetPoints"/> が正なら、目安の回数との差・個人の合計の 1 件をその点と見る。</summary>
    private static Score ScoreOf(Problem p, int[] b, int targetPoints = 0)
    {
        var r = UnifiedViolationChecker.Check(p.State, Unflatten(b, p.S, p.T));
        if (targetPoints <= 0) return new Score(r.Hard, r.WeightedScore);
        var w = ObjectiveWeights.Soft();
        return new Score(r.Hard, r.WeightedScore + r.Breakdown.GetValueOrDefault("apt") * (targetPoints - w.Apt) + r.Breakdown.GetValueOrDefault("c2") * (targetPoints - w.C2));
    }

    /// <summary><see cref="ImproveOptions.EvenPoints"/> で見たときに、採点より増える点（対象のシフトの偏り × 点の差）。</summary>
    internal static long EvenExtra(Problem p, int[] b, ImproveOptions io)
    {
        int Count(int x, int k) { var n = 0; for (var j = 0; j < p.T; j++) if (b[x * p.T + j] == k) n++; return n; }
        long dev = 0;
        for (var g = 0; g < p.GroupMembers.Length; g++)
            if (p.GroupMembers[g].Length >= 2)
                foreach (var k in p.Bucket[g]) if (io.EvenShifts?[k] != false) dev += p.FairDevOfBucket(g, k, x => Count(x, k), members: false).Total;
        return dev * (io.EvenPoints - ObjectiveWeights.Soft().Fair);
    }

    internal sealed class ImproveResult
    {
        public int[] Board = Array.Empty<int>();
        /// <summary>解いた部分の数・採った数・最適まで解けた数・証明済みで飛ばした数。</summary>
        public long Iters, Accepted, Optimal, Skipped;
    }

    internal sealed record ImproveOptions(double MaxSeconds, int Threads, long Seed, Func<bool> Stop)
    {
        /// <summary>部分 1 つの持ち時間の上限（秒）。</summary>
        public double SubSeconds { get; init; } = 4.0;
        /// <summary>「職員 2〜3 人×全日」の部分を「4〜5 人×全日」にする。</summary>
        public bool WideCohort { get; init; }
        /// <summary><see cref="Options.EvenPoints"/>・<see cref="Options.EvenShifts"/> と同じ。採否もこの点で決める（［グループ内の回数をそろえる］）。</summary>
        public int EvenPoints { get; init; }
        public bool[]? EvenShifts { get; init; }
        /// <summary><see cref="Options.TargetPoints"/> と同じ。採否もこの点で決める（［目安の回数に近づける］）。</summary>
        public int TargetPoints { get; init; }
        /// <summary>個人の下限・上限からの外れ量を、どの (職員, シフト) でも開始の盤面より増やさない。</summary>
        public bool KeepRangeOut { get; init; }
    }

    /// <summary>
    /// 個人の下限・上限からの外れ量が board より増えない回数の窓（S*K、-1 は縛らない）: 回数 ∈ [min(lo,n0), max(hi,n0＋空きマス数)]。
    /// 下限・上限の「ある・なし」は採点と同じ。空きマスのある人は上限の窓を空きマスの数だけ広げる（モデルは空きマスを必ず埋める）。
    /// </summary>
    internal static (int[] Min, int[] Max) CountWindowKeepingRange(Problem p, int[] board)
    {
        int[] mn = new int[p.S * p.K], mx = new int[p.S * p.K];
        Array.Fill(mn, -1); Array.Fill(mx, -1);
        for (var i = 0; i < p.S; i++)
        {
            var cnt = new int[p.K];
            var empty = 0;
            for (var j = 0; j < p.T; j++) { var k = board[i * p.T + j]; if (k >= 0 && k < p.K) cnt[k]++; else empty++; }
            for (var k = 0; k < p.K; k++)
            {
                int lo = p.RangeLo[i][k], hi = p.RangeHi[i][k];
                if (lo != int.MinValue && lo != 0 && p.CanDo(i, k)) mn[i * p.K + k] = Math.Min(lo, cnt[k]);
                if (hi != int.MaxValue) mx[i * p.K + k] = Math.Max(hi, cnt[k] + empty);
            }
        }
        return (mn, mx);
    }

    /// <summary>固定した回数（下限＝上限）の目標からの外れ量。固定していなければ -1。</summary>
    private static int PinOff(Problem p, int[] b, int i, int k)
    {
        int lo = p.RangeLo[i][k], hi = p.RangeHi[i][k];
        if (lo == int.MinValue || hi == int.MaxValue || lo != hi) return -1;
        var n = 0;
        for (var j = 0; j < p.T; j++) if (b[i * p.T + j] == k) n++;
        return Math.Abs(n - lo);
    }

    /// <summary>固定した回数を、いまの外れ量の幅に縛る回数の窓（<c>ExactPinRegression</c> と同じ守り）。</summary>
    private static (int[] Min, int[] Max) PinWindow(Problem p, int[] b)
    {
        int[] mn = new int[p.S * p.K], mx = new int[p.S * p.K];
        Array.Fill(mn, -1); Array.Fill(mx, -1);
        for (var i = 0; i < p.S; i++)
            for (var k = 0; k < p.K; k++)
            {
                var d = PinOff(p, b, i, k);
                if (d < 0) continue;
                mn[i * p.K + k] = Math.Max(0, p.RangeLo[i][k] - d); mx[i * p.K + k] = p.RangeLo[i][k] + d;
            }
        return (mn, mx);
    }

    /// <summary>固定した回数のどれも reference より目標から遠ざけていないか。</summary>
    private static bool PinsKept(Problem p, int[] reference, int[] b)
    {
        for (var i = 0; i < p.S; i++)
            for (var k = 0; k < p.K; k++) if (PinOff(p, b, i, k) > PinOff(p, reference, i, k)) return false;
        return true;
    }

    /// <summary>職員 i の行だけで決まる重い違反の量（c1・下限割れ・上限超過）。解く部分を選ぶ重みに使う（採点ではない）。</summary>
    private static long RowLoad(Problem p, int[] b, int i)
    {
        var row = b.AsSpan(i * p.T, p.T).ToArray();
        var cnt = new int[p.K];
        foreach (var k in row) if (k >= 0 && k < p.K) cnt[k]++;
        long v = 0;
        for (var k = 0; k < p.K; k++)
        {
            int lo = p.RangeLo[i][k], hi = p.RangeHi[i][k];
            if (lo != int.MinValue && cnt[k] < lo) v += lo - cnt[k];
            if (hi != int.MaxValue && cnt[k] > hi) v += cnt[k] - hi;
        }
        foreach (var c in p.Cons1) if (p.C1Applies(i, c.ShiftIdx)) v += C1Cost.RowCost(row, c.ShiftIdx, c.Day1, c.Day2);
        return v;
    }

    /// <summary>重みに比例して 1 つ選ぶ（全部 0 なら -1）。</summary>
    private static int PickWeighted(IReadOnlyList<long> w, Random rng)
    {
        var tot = w.Sum();
        if (tot <= 0) return -1;
        var r = rng.NextInt64(tot);
        for (var i = 0; i < w.Count; i++) { if (r < w[i]) return i; r -= w[i]; }
        return w.Count - 1;
    }

    /// <summary>自由にするマスの組の鍵（同じ部分を最適と証明したあと解き直さないため）。</summary>
    private static ulong RegionKey(int[] force)
    {
        var h = 1469598103934665603UL;
        for (var c = 0; c < force.Length; c++) if (force[c] < 0) { h ^= (ulong)c + 1; h *= 1099511628211UL; }
        return h;
    }

    /// <summary>
    /// 全員がそろう日の規則 <paramref name="rule"/> の窓 <paramref name="win"/> を、必須を増やさずにそろえる盤面を探す（C++ <c>allHandsWeek</c>。［全員がそろう日を増やすと］用）。
    /// 自由にするのはグループ全員の全日と全職員のその窓。不足 0 の解が無ければ、いまより 1 日少ない不足で探す。無ければ null。
    /// </summary>
    internal static int[]? AllHandsWeek(Problem p, int[] start, int rule, int win, Options bas)
    {
        var c = p.ConsAllHands[rule];
        int a = c.Wins[win * 3], b = c.Wins[win * 3 + 1];
        var m = p.GroupMembers[c.GroupIdx];
        var now = AllHandsRule.Deficit(Unflatten(start, p.S, p.T), m, new AllHands(c.GroupIdx, c.Banned, new[] { a, b, c.Wins[win * 3 + 2] }));
        if (now <= 0) return null;
        var sw = Stopwatch.StartNew();
        double Left() => bas.MaxSeconds - sw.Elapsed.TotalSeconds;
        var s0 = ScoreOf(p, start);
        var window = PinWindow(p, start);
        var force = (int[])start.Clone();
        FreeCells(p, force, m, 0, p.T);
        FreeCells(p, force, Enumerable.Range(0, p.S), a, b - a + 1);
        foreach (var cap in now > 1 ? new[] { 0, now - 1 } : new[] { 0 })
        {
            if (Left() <= 0.05 || bas.Stop?.Invoke() == true) break;
            var o = bas with { FairFixedRef = true, AllHandsRow = rule, AllHandsWin = win, AllHandsMax = cap, Force = force, CountMin = window.Min, CountMax = window.Max };
            var model = new CpsatModel(p).Build(start, o);
            model.Cp.Le(model.HardCount, s0.Hard);
            model.Cp.Minimize(model.Objective);
            var r = CpRun.Solve(model.Cp.Proto, Prm(o, Math.Max(0.05, Left())), o.Stop);
            if (!CpRun.HasSolution(r)) continue;
            var nb = model.BoardFrom(ValueOf(r));
            if (ScoreOf(p, nb).Hard <= s0.Hard && PinsKept(p, start, nb)) return nb;
        }
        return null;
    }

    /// <summary>
    /// 職員 i のシフト k が個人の下限・上限から外れた回数を 1 回以上減らす盤面を探す（C++ <c>rangeFix</c>。［上限超過・下限割れを減らすと］用）。自由にするのは本人と 2 人の全日で、
    /// 相手はそのシフトの回数に余裕がある人から順に、時間まで。必須・固定した回数の外れ・全職員の外れの合計は増やさない。いちばん重みの小さい盤面を返し、無ければ null。
    /// </summary>
    internal static int[]? RangeFix(Problem p, int[] start, int i, int k, Options bas)
    {
        int S = p.S, T = p.T, K = p.K;
        int Count(int a, int s) { var n = 0; for (var j = 0; j < T; j++) if (start[a * T + j] == s) n++; return n; }
        int Over(int a, int s) => p.RangeHi[a][s] == int.MaxValue ? 0 : Math.Max(0, Count(a, s) - p.RangeHi[a][s]);
        int Under(int a, int s) => p.RangeLo[a][s] is int.MinValue or 0 || !p.CanDo(a, s) ? 0 : Math.Max(0, p.RangeLo[a][s] - Count(a, s));
        int up = Over(i, k), now = Count(i, k);
        if (up + Under(i, k) <= 0) return null;
        long total = 0;
        for (var a = 0; a < S; a++) for (var s = 0; s < K; s++) total += Over(a, s) + Under(a, s);
        // 相手の順: そのシフトをあと何回受け取れるか・渡せるか（制限なしは 5 回とみなす）。担当できない人は最後。
        int Room(int a)
        {
            int lo = p.RangeLo[a][k], hi = p.RangeHi[a][k];
            if (!p.CanDo(a, k)) return -(T + 1);
            return up > 0 ? (hi == int.MaxValue ? 5 : hi - Count(a, k)) : (lo == int.MinValue ? 5 : Count(a, k) - lo);
        }
        var mates = Enumerable.Range(0, S).Where(a => a != i).OrderByDescending(Room).ThenBy(a => a).ToArray();
        var groups = new List<int[]>();
        for (var sum = 1; sum < 2 * mates.Length; sum++)
            for (var a = 0; a < mates.Length; a++) if (sum - a > a && sum - a < mates.Length) groups.Add(new[] { i, mates[a], mates[sum - a] });
        if (groups.Count == 0) groups.Add(mates.Prepend(i).ToArray());
        var (mn, mx) = PinWindow(p, start);
        var c = i * K + k;
        if (up > 0) mx[c] = mx[c] < 0 ? now - 1 : Math.Min(mx[c], now - 1); else mn[c] = Math.Max(mn[c], now + 1);
        var sw = Stopwatch.StartNew();
        double Left() => bas.MaxSeconds - sw.Elapsed.TotalSeconds;
        var s0 = ScoreOf(p, start);
        int[]? best = null;
        var bestScore = default(Score);
        foreach (var g in groups)
        {
            if (Left() <= 0.05 || bas.Stop?.Invoke() == true) break;
            var force = (int[])start.Clone();
            FreeCells(p, force, g, 0, T);
            var o = bas with { RangeOutMax = total - 1, Force = force, CountMin = mn, CountMax = mx };
            var m = new CpsatModel(p).Build(start, o);
            m.Cp.Le(m.HardCount, s0.Hard);
            m.Cp.Minimize(m.Objective);
            var r = CpRun.Solve(m.Cp.Proto, Prm(o, Math.Min(3.0, Math.Max(0.05, Left()))), o.Stop);
            if (!CpRun.HasSolution(r)) continue;
            var nb = m.BoardFrom(ValueOf(r));
            var ns = ScoreOf(p, nb);
            if (ns.Hard > s0.Hard || !PinsKept(p, start, nb) || (best is not null && !ns.Better(bestScore))) continue;
            best = nb; bestScore = ns;
        }
        return best;
    }

    private static void FreeCells(Problem p, int[] force, IEnumerable<int> staff, int j0, int len)
    {
        foreach (var i in staff) Array.Fill(force, -1, i * p.T + j0, len);
    }

    /// <summary>
    /// 自由にするマスを決める（固定する値、自由なマスは -1）。
    /// 0 日の窓×職員（14 人まで）／1 職員 2〜3 人×全日（wide＝4〜5 人）／2 職員 4〜5 人×日の窓
    /// ／3 重い違反の多い職員＋同じグループの 1〜2 人×全日／4 fair の偏りが大きいグループ×日の窓
    /// </summary>
    internal static int[] PickRegion(Problem p, int[] b, int kind, Random rng, bool wide, bool[]? evenShifts = null)
    {
        int S = p.S, T = p.T;
        var force = (int[])b.Clone();
        int Ri(int lo, int hi) => rng.Next(lo, hi + 1);
        List<int> Shuffled(IEnumerable<int> v) { var a = v.ToArray(); rng.Shuffle(a); return a.ToList(); }
        void FreeWindow(IEnumerable<int> staff, int lo, int hi) { var len = Math.Min(T, Ri(lo, hi)); FreeCells(p, force, staff, Ri(0, T - len), len); }
        var all = Enumerable.Range(0, S);
        if (kind == 3)
        {
            var i0 = PickWeighted(all.Select(i => RowLoad(p, b, i)).ToList(), rng);
            if (i0 >= 0)
            {
                var mates = all.Where(x => x != i0 && p.Sgrp[x] == p.Sgrp[i0]).ToList();
                if (mates.Count == 0) mates = all.Where(x => x != i0).ToList();
                FreeCells(p, force, Shuffled(mates).Take(Ri(1, 2)).Append(i0), 0, T);
                return force;
            }
            kind = 1;
        }
        if (kind == 4)
        {
            int Count(int x, int k) { var n = 0; for (var j = 0; j < T; j++) if (b[x * T + j] == k) n++; return n; }
            var dev = p.GroupMembers.Select((m, g) => m.Length < 2 ? 0L : p.Bucket[g].Where(k => evenShifts?[k] != false).Sum(k => (long)p.FairDevOfBucket(g, k, x => Count(x, k), members: false).Total)).ToList();
            var g = PickWeighted(dev, rng);
            if (g >= 0)
            {
                var staff = Shuffled(p.GroupMembers[g]).Take(6).ToList();
                if (staff.Count <= 3) FreeCells(p, force, staff, 0, T); else FreeWindow(staff, 12, 16);
                return force;
            }
            kind = 2;
        }
        var who = Shuffled(all);
        if (kind == 0) FreeWindow(who.Take(14), 4, 7);
        else if (kind == 1) FreeCells(p, force, who.Take(wide ? Ri(4, 5) : Ri(2, 3)), 0, T);
        else FreeWindow(who.Take(Ri(4, 5)), 10, 14);
        return force;
    }

    /// <summary>部分 1 つを解く（必須はいまの最良以下）。残り時間が無ければ null。</summary>
    private static (CpSolverResponse R, CpsatModel M)? SolvePart(Problem p, int[] cur, Score score, Options o, double subSeconds, Func<double> left)
    {
        var m = new CpsatModel(p).Build(cur, o);
        m.Cp.Le(m.HardCount, score.Hard);
        m.Cp.Minimize(m.Objective);
        if (left() <= 0.05) return null;
        CompleteHint(m.Cp.Proto, o, Math.Min(1.0, left()));
        return (CpRun.Solve(m.Cp.Proto, Prm(o, Math.Min(subSeconds, Math.Max(0.05, left()))), o.Stop), m);
    }

    /// <summary>
    /// 盤面の一部だけを自由にした小さい問題を、io.Threads 本が別々に 1 スレッドで解き、最良を共有する（C++ <c>improve</c>。［グループ内の回数をそろえる］・［目安の回数に近づける］用）。
    /// 採否は採点（必須の件数 → 重み）で良くなったときだけ＝開始の盤面より悪い盤面は返さない。
    /// </summary>
    internal static ImproveResult Improve(Problem p, int[] start, ImproveOptions io)
    {
        var res = new ImproveResult();
        var sw = Stopwatch.StartNew();
        double Left() => io.MaxSeconds - sw.Elapsed.TotalSeconds;
        var mu = new object();
        Score Sc(int[] b) { var s = ScoreOf(p, b, io.TargetPoints); return io.EvenPoints > 0 ? s with { W = s.W + EvenExtra(p, b, io) } : s; }
        var best = start; var bestScore = Sc(start);
        var proven = new HashSet<ulong>();   // いまの最良の盤面で最適と証明した部分
        // 開始の盤面から決める（採った盤面はどれもこの窓の中＝途中の最良を出発点にしても解がある）。
        var window = io.KeepRangeOut ? CountWindowKeepingRange(p, start) : default;
        void Work(int t)
        {
            var rng = new Random(unchecked((int)(io.Seed * 1000003L + t * 7919L + 1L)));
            int kind = t % 5, skipRun = 0;
            while (!io.Stop() && Left() > 0)
            {
                int[] cur; Score curScore;
                lock (mu) { cur = best; curScore = bestScore; }
                var o = new Options
                {
                    Workers = 1, RandomSeed = rng.Next(), Stop = io.Stop, FairFixedRef = true, EvenPoints = io.EvenPoints, EvenShifts = io.EvenShifts, TargetPoints = io.TargetPoints,
                    CountMin = window.Min, CountMax = window.Max, Force = PickRegion(p, cur, kind, rng, io.WideCohort, io.EvenShifts),
                };
                kind = (kind + 1) % 5;
                var key = RegionKey(o.Force);
                // 小さい問題で全部が証明済みになっても空回りしないよう、続けて飛ばすのは 200 回まで。
                bool known; lock (mu) known = ReferenceEquals(cur, best) && proven.Contains(key);
                if (known && ++skipRun < 200) continue;
                skipRun = 0;
                if (SolvePart(p, cur, curScore, o, io.SubSeconds, Left) is not { } part) break;
                var solved = CpRun.HasSolution(part.R);
                var nb = solved ? part.M.BoardFrom(ValueOf(part.R)) : cur;
                var ns = solved ? Sc(nb) : curScore;
                lock (mu)
                {
                    res.Iters++;
                    if (part.R.Status == CpSolverStatus.Optimal) { res.Optimal++; if (ReferenceEquals(cur, best)) proven.Add(key); }
                    if (solved && ns.Better(bestScore)) { best = nb; bestScore = ns; res.Accepted++; proven.Clear(); }
                }
            }
        }
        Parallel(Math.Max(1, io.Threads), Work);
        res.Board = best;
        return res;
    }

    /// <summary>n 本のスレッドで走らせ、全部の終わりを待つ。どれかの例外は待ってから投げ直す（スレッドの中で投げたままにするとプロセスごと落ちる）。</summary>
    private static void Parallel(int n, Action<int> work)
    {
        Exception? failed = null;
        void Guarded(int t) { try { work(t); } catch (Exception e) { Interlocked.CompareExchange(ref failed, e, null); } }
        var th = Enumerable.Range(1, n - 1).Select(t => new Thread(() => Guarded(t)) { IsBackground = true, Name = "magi-cpsat-part" }).ToList();
        th.ForEach(t => t.Start());
        Guarded(0);
        th.ForEach(t => t.Join());
        if (failed is not null) throw new InvalidOperationException("CP-SAT の解き直しに失敗", failed);
    }

    /// <summary>
    /// 最終盤面の解き直し（C++ <c>polishBoard</c>）: 部分を 1 つずつ io.Threads のワーカーで解き、採点で良くなったときだけ採る。
    /// 組＝違反量（<see cref="RowLoad"/>）の和が大きい k 人の組×全日を大きい順に（採ったら並べ直して先頭から）。窓＝<see cref="PickRegion"/> の 5 種。
    /// 使った時間が全体の windowPct % に届くまでと、組が尽きたあとに窓を解く。組が尽き、窓も証明済みしか引けなくなったら早く終わる。
    /// 下限＝上限で固定した回数は目標から遠ざけない。
    /// </summary>
    internal static ImproveResult PolishBoard(Problem p, int[] start, ImproveOptions io, int k, int windowPct)
    {
        var res = new ImproveResult { Board = start };
        int S = p.S, T = p.T;
        if (start.Length != S * T || k < 1 || k > S) return res;
        var sw = Stopwatch.StartNew();
        double Left() => io.MaxSeconds - sw.Elapsed.TotalSeconds;
        var all = Combinations(S, k);
        var best = start; var bestScore = ScoreOf(p, start);
        var order = new Queue<int[]>();
        var provenWindow = new HashSet<ulong>();
        void Restart()
        {
            provenWindow.Clear();
            var load = Enumerable.Range(0, S).Select(i => RowLoad(p, best, i)).ToArray();
            order = new Queue<int[]>(all.OrderByDescending(c => c.Sum(i => load[i])));
        }
        Restart();
        var rng = new Random(unchecked((int)(io.Seed * 1000003L + 1L)));
        double spentGroup = 0, spentWindow = 0;
        int kind = 0, skipRun = 0;   // skipRun: 証明済みの窓を続けて引いた回数。200 で「窓は尽きた」とみなす
        while (!io.Stop() && Left() > 0)
        {
            bool groupLeft = order.Count > 0, windowLeft = skipRun < 200;
            if (!groupLeft && !windowLeft) break;
            var window = windowLeft && (!groupLeft || spentWindow * (100 - windowPct) < spentGroup * windowPct);
            var begin = sw.Elapsed.TotalSeconds;
            int[] force;
            ulong key = 0;
            if (window)
            {
                force = PickRegion(p, best, kind, rng, io.WideCohort);
                kind = (kind + 1) % 5;
                key = RegionKey(force);
                if (provenWindow.Contains(key)) { res.Skipped++; skipRun++; continue; }
            }
            else { force = (int[])best.Clone(); FreeCells(p, force, order.Dequeue(), 0, T); }
            skipRun = 0;
            var (mn, mx) = PinWindow(p, best);
            var o = new Options { Workers = Math.Max(1, io.Threads), RandomSeed = rng.Next(), Stop = io.Stop, FairFixedRef = window, Force = force, CountMin = mn, CountMax = mx };
            if (SolvePart(p, best, bestScore, o, io.SubSeconds, Left) is not { } part) break;
            var took = sw.Elapsed.TotalSeconds - begin;
            if (window) spentWindow += took; else spentGroup += took;
            res.Iters++;
            var optimal = part.R.Status == CpSolverStatus.Optimal;
            if (optimal) res.Optimal++;
            if (CpRun.HasSolution(part.R))
            {
                var nb = part.M.BoardFrom(ValueOf(part.R));
                var ns = ScoreOf(p, nb);
                if (ns.Better(bestScore) && PinsKept(p, start, nb)) { best = nb; bestScore = ns; res.Accepted++; Restart(); continue; }
            }
            if (window && optimal) provenWindow.Add(key);
        }
        res.Board = best;
        return res;
    }

    /// <summary>
    /// lo〜hi 日（0 始まり、両端を含む）×全員だけを自由にして 1 回解く（C++ <c>solveDays</c>。希望を 1 件外したときの見込みの試算）。
    /// 必須は start より増やさず、下限＝上限で固定した回数は目標から遠ざけない。採点で良くなったときだけ盤面を差し替える。
    /// </summary>
    internal static ImproveResult SolveDays(Problem p, int[] start, ImproveOptions io, int lo, int hi)
    {
        var res = new ImproveResult { Board = start };
        if (start.Length != p.S * p.T) return res;
        var sw = Stopwatch.StartNew();
        var s0 = ScoreOf(p, start);
        var force = (int[])start.Clone();
        for (var i = 0; i < p.S; i++) for (var j = Math.Max(0, lo); j <= Math.Min(p.T - 1, hi); j++) force[i * p.T + j] = -1;
        var (mn, mx) = PinWindow(p, start);
        var o = new Options { Workers = Math.Max(1, io.Threads), RandomSeed = io.Seed, Stop = io.Stop, FairFixedRef = true, Force = force, CountMin = mn, CountMax = mx };
        if (SolvePart(p, start, s0, o, io.MaxSeconds, () => io.MaxSeconds - sw.Elapsed.TotalSeconds) is not { } part) return res;
        res.Iters = 1;
        if (part.R.Status == CpSolverStatus.Optimal) res.Optimal = 1;
        if (!CpRun.HasSolution(part.R)) return res;
        var nb = part.M.BoardFrom(ValueOf(part.R));
        if (ScoreOf(p, nb).Better(s0) && PinsKept(p, start, nb)) { res.Board = nb; res.Accepted = 1; }
        return res;
    }

    /// <summary>0..n-1 から k 個を選ぶ組を、辞書順にすべて。</summary>
    private static List<int[]> Combinations(int n, int k)
    {
        var all = new List<int[]>();
        var idx = Enumerable.Range(0, k).ToArray();
        while (true)
        {
            all.Add((int[])idx.Clone());
            var pos = k - 1;
            while (pos >= 0 && idx[pos] == n - k + pos) pos--;
            if (pos < 0) return all;
            idx[pos]++;
            for (var q = pos + 1; q < k; q++) idx[q] = idx[q - 1] + 1;
        }
    }
}
