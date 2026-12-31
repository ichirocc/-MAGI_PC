using System.Diagnostics;
using MagiEngine.Model;
using MagiEngine.Tests.Fixtures;
using MagiEngine.Tests.TestSupport;
using MagiEngine.V6;
using Xunit.Abstractions;

namespace MagiEngine.Tests.V6;

/// <summary>CP-SAT を実データで動かして、返す盤面・下限・止まり方が約束どおりかを確かめる（C# だけのテスト。Android のホストには CP-SAT が無い）。</summary>
[Collection("PolishGateGlobal")]
public class CpsatSolveTest : IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly CpsatOn _on = new();
    public CpsatSolveTest(ITestOutputHelper o) { _out = o; ObjectiveWeights.Method = ObjectiveMethod.Priority; }
    public void Dispose() { ObjectiveWeights.Method = ObjectiveMethod.Weights; _on.Dispose(); }

    private static (MagiState St, Problem P, int[][] B) Load(string f)
    {
        var st = StateJsonSerializer.Parse(FixtureLoader.ReadRaw(f + ".json"));
        var p = new Problem(st);
        return (st, p, ScheduleUtil.NormalizeSchedule(st.Schedule.Select(r => r.ToArray()).ToArray(), p));
    }

    [Fact]
    public void NativeLibraryLoads() => Assert.True(CpsatBridge.Available, CpsatBridge.UnavailableReason);

    [Theory]
    [InlineData("golden_state")]
    [InlineData("sept2026_state")]
    [InlineData("oct2026_grid_state")]
    public void CoRunBoundsHoldForItsOwnBoard(string fixture)
    {
        var (st, p, b) = Load(fixture);
        var run = new CpsatCoRun(p);
        run.Start(b, 6, 2, 1);
        Thread.Sleep(5_000);
        var r = run.Finish();
        Assert.False(run.Lingered);
        Assert.NotNull(r.Board);
        var rep = UnifiedViolationChecker.Check(st, r.Board!);
        _out.WriteLine($"{fixture}: 入力 必須{UnifiedViolationChecker.Check(st, b).Hard} 解 必須{rep.Hard} 重み{rep.WeightedScore} 下限 必須{r.HardBound}（証明 {r.HardProven}） 重み{r.WeightedBound}");
        Assert.Equal(r.Hard, rep.Hard);
        Assert.True(r.HardBound <= rep.Hard);
        Assert.True(r.WeightedBound <= rep.WeightedScore);
        Assert.True(CpsatCoRun.InDomain(p, b, r.Board!));
    }

    [Fact]
    public void StopsSoonAfterTheSignal()
    {
        var (_, p, b) = Load("sept2026_state");
        var run = new CpsatCoRun(p);
        run.Start(b, 60, 2, 1);
        Thread.Sleep(1_500);
        var sw = Stopwatch.StartNew();
        run.Finish();
        Assert.False(run.Lingered);
        Assert.True(sw.ElapsedMilliseconds < 8_000, $"{sw.ElapsedMilliseconds}ms");
    }

    [Theory]
    [InlineData("golden_state")]
    [InlineData("sept2026_state")]
    public void PolishNeverReturnsAWorseBoard(string fixture)
    {
        var (st, p, b) = Load(fixture);
        var start = p.WithManualPins(b);
        var rep = UnifiedViolationChecker.Check(st, start);
        var r = CpsatResolve.Polish(st, p, start, start, rep, 5_000, 1, () => false);
        Assert.NotNull(r);
        _out.WriteLine(r!.Line);
        Assert.False(UnifiedViolationChecker.BetterReport(rep, r.Report));
        Assert.Equal(r.Report.WeightedScore, UnifiedViolationChecker.Check(st, r.Board).WeightedScore);
        if (r.Took) Assert.True(CpsatResolve.Adoptable(p, start, start, rep, r.Board, r.Report));
    }

    [Fact]
    public void ExplainsWhyHardViolationsRemain()
    {
        var (st, p, b) = Load("blocked_covu_state");
        var cores = HardCauses.Explain(p, b);
        Assert.NotNull(cores);
        foreach (var c in cores!) _out.WriteLine($"{c.Minimal}: {string.Join(" / ", c.Causes)}");
        Assert.True(cores.Count <= UnifiedViolationChecker.Check(st, b).Hard);
        var used = cores.SelectMany(c => c.Causes).ToList();
        Assert.Equal(used.Count, used.Distinct().Count());   // 核どうしは互いに素
    }

    /// <summary>期待値は Android の <c>HardExplainer::wishLadder</c> と、別に書いた求解（全段 OPTIMAL）が出した最少。</summary>
    [Fact]
    public void WishLadderFindsTheFewestHardForEachNumberOfWishes()
    {
        var (st, p, b) = Load("blocked_covu_state");
        var ladder = HardCauses.FindWishLadder(st, b, seconds: 60)!;
        foreach (var r in ladder.Rungs) _out.WriteLine($"{r.Hard} caps={r.CapDays}: {string.Join(" / ", r.Wishes)}");
        Assert.True(ladder.Complete);
        Assert.Equal(new[] { (4, 0), (2, 1), (1, 2), (0, 3) }, ladder.Rungs.Select(r => (r.Hard, r.Wishes.Count)));
        Assert.All(ladder.Rungs.SelectMany(r => r.Wishes), w => Assert.Equal(p.Wish[w.Staff][w.Day], w.Shift));
    }

    [Fact]
    public void WithoutTheNativeLibraryEverythingStepsAside()
    {
        var (st, p, b) = Load("golden_state");
        CpsatBridge.ForceUnavailable = true;
        Assert.False(CpsatBridge.Available);
        Assert.Null(CpsatResolve.Polish(st, p, b, b, UnifiedViolationChecker.Check(st, b), 10_000, 1, () => false));
        Assert.Null(HardCauses.Explain(p, b));
        Assert.Null(HardCauses.FindWishLadder(st, b));
    }

    private Task<V6FinalPort.ActionResult> Run(MagiState st, int seconds, CancellationToken ct = default) =>
        V6FinalPort.HandleOptimize(st, seconds, workers: 2, seed: 1, cancellationToken: ct);

    /// <summary>作成の全体: 下限が付き、段が動き、採った勤務表は下限以上で入力より悪くない。</summary>
    [Fact]
    public async Task OptimizeUsesTheSolverAndReportsItsBound()
    {
        var (st, _, b) = Load("golden_state");
        var r = await Run(st, 10);
        foreach (var l in r.Logs.Where(l => l.Tag is "CP-SAT" or "TIME" or "スコア収支" or "StopSummary")) _out.WriteLine(l.Message);
        Assert.NotNull(r.Bound);
        Assert.True(r.Bound!.HardBound <= r.Report.Hard);
        Assert.True(r.Bound.WeightedBound <= r.Report.WeightedScore);
        Assert.False(UnifiedViolationChecker.BetterReport(UnifiedViolationChecker.Check(st, b), r.Report));
        Assert.True(r.Time!.TotalMs < 40_000, $"{r.Time.TotalMs}ms");
    }

    /// <summary>止める操作は CP-SAT の段の途中でもすぐ効く（例外で返る）。</summary>
    [Fact]
    public async Task CancelInterruptsTheSolverStages()
    {
        var (st, _, _) = Load("golden_state");
        using var cts = new CancellationTokenSource(14_000);   // 探索 10 秒のあと＝後処理か組の解き直しの途中
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(st, 10, cts.Token));
        Assert.True(sw.ElapsedMilliseconds < 22_000, $"{sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public async Task WithoutTheNativeLibraryOptimizeStillWorks()
    {
        var (st, _, _) = Load("golden_state");
        CpsatBridge.ForceUnavailable = true;
        var r = await Run(st, 3);
        Assert.Null(r.Bound);
        Assert.Contains(r.Logs, l => l.Tag == "CP-SAT" && l.Message.Contains("探索だけで作成した"));
    }

    /// <summary>［グループ内の回数をそろえる］: ばらつきを減らし、必須・個人の範囲の外れを増やさない。選んだシフトだけでも同じ。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EvensTheCountsWithoutNewBreaches(bool oneShift)
    {
        var (st, p, b) = Load("oct2026_grid_state");
        var r = GroupCountEqualizer.EvenWithCpsat(st, b, oneShift ? new HashSet<int> { 0 } : null, 6, 2)!;
        _out.WriteLine($"ばらつき {r.SpreadBefore}→{r.SpreadAfter}・必須 {r.Before.Hard}→{r.After.Hard}・重み {r.Before.WeightedScore}→{r.After.WeightedScore}・採った {r.Accepted}");
        Assert.False(r.NoTarget);
        Assert.True(r.After.Hard <= r.Before.Hard);
        Assert.Equal(0, GroupCountEqualizer.RangeOutGrown(p, b, r.Board));
        Assert.True(r.SpreadAfter < r.SpreadBefore);
    }

    /// <summary>［目安の回数に近づける］: 目安の回数との差を減らし、必須・個人の範囲の外れを増やさない。</summary>
    [Fact]
    public void ApproachesTheTargetsWithoutNewBreaches()
    {
        var (st, p, b) = Load("oct2026_grid_state");
        var r = TargetCountSolver.Solve(st, b, 6, 2)!;
        _out.WriteLine($"差 {r.SpreadBefore}→{r.SpreadAfter}・必須 {r.Before.Hard}→{r.After.Hard}・重み {r.Before.WeightedScore}→{r.After.WeightedScore}・採った {r.Accepted}");
        Assert.True(r.After.Hard <= r.Before.Hard);
        Assert.Equal(0, GroupCountEqualizer.RangeOutGrown(p, b, r.Board));
        Assert.True(r.SpreadAfter < r.SpreadBefore);
    }

    /// <summary>差が無ければ CP-SAT を走らせず開始の盤面を返す。差は、目安の回数との差の回数と、足りない個人の合計の件数。</summary>
    [Fact]
    public void TargetGapCountsTargetsAndMissingTotals()
    {
        var sched = new[] { 9, 5 }.Select(n => (IReadOnlyList<int>)Enumerable.Range(0, 14).Select(j => j < n ? 1 : 0).ToArray()).ToList();
        MagiState State(string apt, string? total) => MinimalState.Build(startDate: "2026-12-01", endDate: "2026-12-14",
            shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("D", "D", "", "") }, groups: new List<Group> { new("G0", "G0") },
            staffList: new List<Staff> { new("s0", 0), new("s1", 0) }, groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1 } },
            groupShiftApt: new List<IReadOnlyList<string>> { new List<string> { "", apt } }, cons2: total is null ? null : new List<C2Row> { new("D", total) }, schedule: sched);
        long Gap(MagiState st) => TargetCountSolver.GapOf(UnifiedViolationChecker.Check(st, sched.Select(r => r.ToArray()).ToArray()));
        Assert.Equal(0, Gap(State("", null)));
        Assert.Equal(4, Gap(State("7", null)));
        Assert.Equal(5, Gap(State("7", "8")));
        var none = TargetCountSolver.Solve(State("", null), sched.Select(r => r.ToArray()).ToArray(), 1, 1)!;
        Assert.True(none.NoTarget);
        Assert.Equal(sched, none.Board.Select(r => (IReadOnlyList<int>)r).ToList());
    }
}
