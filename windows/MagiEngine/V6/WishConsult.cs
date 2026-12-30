using MagiEngine.Model;

namespace MagiEngine.V6;

/// <summary>
/// 希望を 1 件ずつ外し、その日の前後 <see cref="Half"/> 日×全員を解き直して、相談すると勤務表が良くなる希望を探す（Kotlin <c>WishConsult</c>）。計算だけ＝state・盤面・保存には書かない。
/// 比べる元は、何も外さずに同じ日を解き直した結果。見込みと作り直した結果の比べは Android 側 <c>tools/loop/results/covo-floor-2026-12-30/</c>。
/// </summary>
public static class WishConsult
{
    public const int Half = 3;
    public const long PerSolveMs = 4_000L;
    private const long Seed = 77L;

    public sealed record Cell(int Staff, int Day, int Shift);

    /// <summary>1 件分の結果。Drop＝元の盤面の重みに対する、比べる元からの減り（増えたら負）。</summary>
    public sealed record Row(Cell Cell, int HardControl, int Hard, double Drop)
    {
        public bool Helps => Hard < HardControl || (Hard == HardControl && Drop >= RestCapTrial.ClearDrop);
        public int DropPercent => (int)Math.Floor(Drop * 100 + 0.5);
    }

    /// <summary>Unsettled＝何も外さない解き直しだけではっきり良くなった日がある（<see cref="RestCapTrial.Unsettled"/>）。</summary>
    public sealed record Outcome(IReadOnlyList<Row> Rows, bool Unsettled);

    /// <summary>lo〜hi 日×全員を解き直した盤面。良くならなければ board のまま、使えない環境では null。</summary>
    public delegate int[][]? Solver(MagiState state, Problem problem, int[][] board, ViolationReport before, int lo, int hi);

    /// <summary>試す希望（実現できる希望だけ。手動固定のマスは外しても動かないので除く）。日の順。</summary>
    public static IReadOnlyList<Cell> Cells(MagiState state)
    {
        var p = new Problem(state);
        return Enumerable.Range(0, p.T).SelectMany(j => Enumerable.Range(0, p.S)
            .Where(i => p.WishFixed(i, j) && !p.Pinned(i, j)).Select(i => new Cell(i, j, p.Wish[i][j]))).ToList();
    }

    public static MagiState Without(MagiState state, Cell c)
    {
        var wishes = new Dictionary<string, int>(state.Wishes);
        wishes.Remove($"{c.Staff},{c.Day}");
        return state with { Wishes = wishes };
    }

    /// <summary><paramref name="threads"/> 本で並べて試し、終わるまで戻らない。<paramref name="onDone"/> は 1 件終わるごとに、終わった分だけを渡して呼ぶ（別スレッドから）。解けなければ null。</summary>
    public static Outcome? Run(MagiState state, int[][] board, IReadOnlyList<Cell> cells, int threads, Solver solver, Func<bool> shouldStop, Action<IReadOnlyList<Row>>? onDone = null)
    {
        var before = UnifiedViolationChecker.Check(state, board);
        var days = cells.Select(c => c.Day).Distinct().ToList();
        if (Parallel(days, threads, shouldStop, d => Solved(state, board, d, solver)) is not { } controls) return null;
        if (controls.Any(c => c is not null && RestCapTrial.Unsettled(before, c))) return new Outcome(Array.Empty<Row>(), Unsettled: true);
        var byDay = days.Zip(controls).ToDictionary(x => x.First, x => x.Second);
        var rows = new List<Row>();
        var tried = Parallel(cells, threads, shouldStop, c =>
        {
            if (byDay[c.Day] is not { } control || Solved(Without(state, c), board, c.Day, solver) is not { } after) return null;
            var drop = before.WeightedScore > 0.0 ? (control.WeightedScore - after.WeightedScore) / before.WeightedScore : 0.0;
            var row = new Row(c, control.Hard, after.Hard, drop);
            lock (rows) { rows.Add(row); onDone?.Invoke(rows.ToList()); }
            return row;
        });
        return tried is null ? null : new Outcome(rows, Unsettled: false);
    }

    private static ViolationReport? Solved(MagiState state, int[][] board, int day, Solver solver)
    {
        var p = new Problem(state);
        var before = UnifiedViolationChecker.Check(state, board);
        if (solver(state, p, board, before, Math.Max(0, day - Half), Math.Min(p.T - 1, day + Half)) is not { } b) return null;
        var after = UnifiedViolationChecker.Check(state, b);
        return CpsatResolve.Adoptable(p, board, board, before, b, after) ? after : before;
    }

    /// <summary>順に取り出して並べて計算する。止められたら残りは null のまま、どれかが解けなければ全体が null。</summary>
    private static TB?[]? Parallel<TA, TB>(IReadOnlyList<TA> items, int threads, Func<bool> shouldStop, Func<TA, TB?> f) where TB : class
    {
        var result = new TB?[items.Count];
        int next = -1, failed = 0;
        void Work()
        {
            while (!shouldStop() && Volatile.Read(ref failed) == 0)
            {
                var x = Interlocked.Increment(ref next);
                if (x >= items.Count) break;
                var r = f(items[x]);
                if (r is null && !shouldStop()) Volatile.Write(ref failed, 1);
                result[x] = r;
            }
        }
        Task.WaitAll(Enumerable.Range(0, Math.Clamp(threads, 1, Math.Max(1, items.Count)))
            .Select(_ => Task.Factory.StartNew(Work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray());
        return failed != 0 ? null : result;
    }

    /// <summary>CP-SAT で解く実体（1 件 1 本）。</summary>
    public static Solver Cpsat(Func<bool> shouldStop) => (_, p, b, before, lo, hi) =>
        before.Total <= 0 ? b : CpsatResolve.Run(p, b, PerSolveMs / 1000.0, 1, Seed, shouldStop, days: (lo, hi))?.Board;

    public static int Threads => CpsatBridge.SolveThreads;
}
