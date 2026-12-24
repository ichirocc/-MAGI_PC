using MagiEngine.Model;
using MagiEngine.Tests.Fixtures;
using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>解き直した盤面を採ってよい条件（<see cref="CpsatResolve.Adoptable"/>、Kotlin <c>RelinkAdoptionTest</c> の写し）。</summary>
public class RelinkAdoptionTest
{
    private static MagiState Golden() => StateJsonSerializer.Parse(FixtureLoader.ReadRaw("golden_state.json"));

    [Fact]
    public async Task 採点で良く固定を守る盤面だけを採る()
    {
        var st = Golden(); var p = ScheduleUtil.CachedProblem(st);
        var worse = p.WithManualPins(ScheduleUtil.NormalizeSchedule(st.Schedule.Select(r => r.ToArray()).ToArray(), p));
        var better = await V6NativeOptimizer.SoftPolishOnly(st, worse, 3);
        var rw = UnifiedViolationChecker.Check(st, worse); var rb = UnifiedViolationChecker.Check(st, better);
        Assert.True(UnifiedViolationChecker.BetterReport(rb, rw));
        Assert.Equal(!V6SearchOperators.ExactPinRegression(p, worse, better) && p.KeepsWishPins(worse, better), CpsatResolve.Adoptable(p, worse, worse, rw, better, rb));
        Assert.False(CpsatResolve.Adoptable(p, better, better, rb, worse, rw));
        Assert.False(CpsatResolve.Adoptable(p, better, better, rb, better, rb));
    }

    [Fact]
    public async Task CPSATの無い環境では解き直しを飛ばし今までの研磨だけをする()
    {
        var st = Golden(); var p = ScheduleUtil.CachedProblem(st);
        var b = ScheduleUtil.NormalizeSchedule(st.Schedule.Select(r => r.ToArray()).ToArray(), p);
        var line = "";
        var r = await V6NativeOptimizer.SoftPolishOnly(st, b, 1, relink: true, onLine: s => line = s);
        Assert.Equal("", line);
        Assert.False(UnifiedViolationChecker.BetterReport(UnifiedViolationChecker.Check(st, b), UnifiedViolationChecker.Check(st, r)));
    }
}
