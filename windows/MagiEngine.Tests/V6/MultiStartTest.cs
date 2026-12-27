using MagiEngine.Model;
using MagiEngine.Tests.Fixtures;
using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>長い「おまかせ」: 短い作成を 3 回して一番良い表を採る。途中で見せる採点・途中経過は前の回の最良より悪くしない（Kotlin <c>MultiStartTest</c> の 1 対 1 移植）。</summary>
public class MultiStartTest : IDisposable
{
    private readonly MagiState _st = StateJsonSerializer.Parse(FixtureLoader.ReadRaw("sample_state_v6.json"));
    private int[][] Good => _st.Schedule.ToIntArray2D();

    /// <summary>1 行を全部同じシフトにした、必ず悪い表。</summary>
    private int[][] Bad(int n) { var b = Good; for (var j = 0; j < b[n].Length; j++) b[n][j] = b[n][0]; return b; }

    private V6FinalPort.ActionResult Result(int[][] b, bool stopped = false)
    {
        var rep = UnifiedViolationChecker.Check(_st, b);
        return new V6FinalPort.ActionResult(b, rep, "optimize:RSI→ALNS", V6FinalPort.BuildBusyDetail(_st, ""), rep.Logs,
            Bound: stopped ? new V6FinalPort.BoundSummary(rep.Hard, true, 0L, rep.WeightedScore, 0.0, StoppedByGap: true) : null);
    }

    private static readonly V6FinalPort.AlgorithmLabel Label = V6FinalPort.GetAlgorithmLabel(300);
    private readonly bool _polish = PolishGate.CpsatCohortPolish;

    // 前のテストが残した途中最良（別の大きさの表）が混ざらないように空から始める。
    public MultiStartTest() { PolishGate.CpsatCohortPolish = false; V6NativeOptimizer.KeepBest(null); V6NativeOptimizer.ResetLiveBestForTest(); }
    public void Dispose() { PolishGate.CpsatCohortPolish = _polish; V6NativeOptimizer.KeepBest(null); V6NativeOptimizer.ResetLiveBestForTest(); }

    [Fact]
    public void TheSearchTimeOfOneRunLeavesTheLastPolish()
    {
        Assert.Equal(65, MultiStart.SearchSec(300, polish: true));
        Assert.Equal(86, MultiStart.SearchSec(300, polish: false));
        const int reserve = V6FinalPort.PostReserveSec + V6FinalPort.ChainReserveSec;
        for (var sec = MultiStart.MinSec; sec <= V6FinalPort.MaxOptimizeSec; sec++)
            foreach (var p in new[] { true, false })
            {
                var one = MultiStart.SearchSec(sec, p);
                Assert.True(one > 30 && one < MultiStart.MinSec, $"{sec} 秒: 1 回 {one} 秒");
                Assert.True(MultiStart.Runs * (one + reserve) <= sec + reserve);
            }
    }

    [Fact]
    public async Task TakesTheBestRunAndNeverReportsWorseThanAnEarlierRun()
    {
        var good = Good;
        var boards = new[] { Bad(0), good, Bad(1) };
        var goodRep = UnifiedViolationChecker.Check(_st, good);
        Assert.All(new[] { boards[0], boards[2] }, b => Assert.True(UnifiedViolationChecker.BetterReport(goodRep, UnifiedViolationChecker.Check(_st, b)), "前提"));
        var seeds = new List<long?>(); var told = new List<ViolationReport>(); var n = 0; var best = good;
        var r = await MultiStart.Run(_st, 300, 7L, Label, (_, rep, _, _) => { if (rep is not null) told.Add(rep); }, (sec, seed, from, tell) =>
        {
            Assert.Equal(MultiStart.SearchSec(300, false), sec);
            seeds.Add(seed);
            if (n == 0) Assert.Null(from);   // 1 回目は元の表から
            else Assert.InRange(from!.Select((row, i) => row.Where((k, j) => k != best[i][j]).Count()).Sum(), 1, from!.Length * from[0].Length * MultiStart.KickPercent / 100);
            var b = boards[n++];
            if (n <= 2) best = b;
            tell!("探索", UnifiedViolationChecker.Check(_st, b), 0L, 0L);
            return Task.FromResult(Result(b));
        }, CancellationToken.None);
        Assert.Equal(3, n); Assert.Equal(3, seeds.Distinct().Count());
        Assert.Equal(good, r.Schedule);
        Assert.Equal("optimize:MULTI_START", r.Phase);
        Assert.Equal(2, r.Alternatives.Count);
        Assert.False(UnifiedViolationChecker.BetterReport(told[1], told[2]), "前の回より悪い採点を知らせた");
        // 途中経過も 3 回目の悪い表へ戻らない
        V6NativeOptimizer.PublishLiveBest(UnifiedViolationChecker.Check(_st, Bad(1)), Bad(1));
        Assert.Equal(good, V6NativeOptimizer.LiveBest!.Select(row => row.ToArray()).ToArray());
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(MultiStart.PhaseStallMs)]
    public async Task RunsThatEndEarlyMakeRoomForAnotherOnlyWhenPhasesMayStop(long stall)
    {
        var secs = new List<int>();
        await MultiStart.Run(_st, 300, null, Label, null, (sec, _, _, _) => { secs.Add(sec); return Task.FromResult(Result(Good)); }, CancellationToken.None, phaseStallMs: stall);
        if (stall == 0L) Assert.Equal(3, secs.Count); else Assert.True(secs.Count >= 4, $"{secs.Count} 回");
        Assert.All(secs, s => Assert.InRange(s, MultiStart.MinExtraSec, MultiStart.SearchSec(300, false)));
    }

    [Fact]
    public async Task StopsWhenAnotherRunCannotHelp()
    {
        var n = 0;
        await MultiStart.Run(_st, 300, null, Label, null, (_, _, _, _) => { n++; return Task.FromResult(Result(Good, stopped: true)); }, CancellationToken.None);
        Assert.Equal(1, n);
    }
}
