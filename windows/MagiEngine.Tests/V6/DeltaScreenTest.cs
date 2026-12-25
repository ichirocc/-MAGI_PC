using System.Text.RegularExpressions;
using MagiEngine.Model;
using MagiEngine.Tests.Fixtures;
using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>Kotlin <c>DeltaScreenTest</c> の移植: 差分での候補の採点（<see cref="DeltaScreen"/>）がチェッカーの比較キーと一致し、研磨の結果を変えないこと。</summary>
[Collection("PolishGateGlobal")]
public class DeltaScreenTest
{
    private static readonly string[] Files =
    {
        "golden_state.json", "sample_state_v6.json", "blocked_covu_state.json",
        "sept2026_state.json", "oct2026_grid_state.json", "full_coverage_state.json",
    };

    private static readonly ObjectiveMethod[] Methods = Enum.GetValues<ObjectiveMethod>();

    private static MagiState Load(string name) => StateJsonSerializer.Parse(FixtureLoader.ReadRaw(name));

    private static void WithMethod(ObjectiveMethod m, Action body)
    {
        var saved = ObjectiveWeights.Method;
        ObjectiveWeights.Method = m;
        try { body(); } finally { ObjectiveWeights.Method = saved; }
    }

    private static T WithScreen<T>(bool on, Func<T> body)
    {
        var saved = DeltaScreen.Enabled;
        DeltaScreen.Enabled = on;
        try { return body(); } finally { DeltaScreen.Enabled = saved; }
    }

    [Fact]
    public void keyMatchesCheckerForMultiCellCandidates()
    {
        int compared = 0;
        foreach (var m in Methods) WithMethod(m, () =>
        {
            for (int x = 0; x < Files.Length; x++)
            {
                var st = Load(Files[x]);
                var p = new Problem(st);
                var start = ScheduleUtil.NormalizeSchedule(st.Schedule.ToIntArray2D(), p);
                if (start.Any(row => row.Any(v => v < 0 || v >= p.K))) continue;
                var screen = new DeltaScreen(p);
                var rng = new JavaRandom(x + 1L);
                for (int n = 0; n < 60; n++)
                {
                    var cand = start.Copy2D();
                    for (int c = 1 + rng.NextInt(12); c > 0; c--) cand[rng.NextInt(p.S)][rng.NextInt(p.T)] = rng.NextInt(p.K);
                    var rep = UnifiedViolationChecker.Check(st, cand);
                    Assert.Equal(new[] { (long)rep.Hard, (long)rep.WeightedScore, (long)rep.Total }, screen.Key(cand));
                    compared++;
                }
            }
        });
        Assert.True(compared > 0);
    }

    [Fact]
    public void personalJointLnsReturnsTheSameBoardWithAndWithoutTheScreen()
    {
        var cfg = new PersonalBalanceJointLnsPolish.Config(MaxMillis: 60_000L, MaxEvaluations: 600);
        foreach (var m in Methods) WithMethod(m, () =>
        {
            foreach (var f in Files)
            {
                var st = Load(f);
                var full = WithScreen(false, () => PersonalBalanceJointLnsPolish.Apply(st, st.Schedule.ToIntArray2D(), cfg));
                var delta = WithScreen(true, () => PersonalBalanceJointLnsPolish.Apply(st, st.Schedule.ToIntArray2D(), cfg));
                Assert.True(ScheduleUtil.ContentDeepEquals(full.NewSchedule, delta.NewSchedule), $"{f} {m}");
                Assert.Equal(full.Report?.WeightedScore, delta.Report?.WeightedScore);
                Assert.Equal(full.Logs.Select(l => l.Message), delta.Logs.Select(l => l.Message));
            }
        });
    }

    [Fact]
    public void c1BeamReturnsTheSameBoardWithAndWithoutTheScreen()
    {
        static IEnumerable<string> NoMs(IEnumerable<MirrorLog> logs) => logs.Select(l => Regex.Replace(l.Message, "/\\d+ms", "/_ms"));
        foreach (var m in Methods) WithMethod(m, () =>
        {
            foreach (var f in Files)
            {
                var st = Load(f);
                var full = WithScreen(false, () => V6HotfixPasses.ApplyC1BeamPolish(st, st.Schedule.ToIntArray2D(), maxSteps: 12));
                var delta = WithScreen(true, () => V6HotfixPasses.ApplyC1BeamPolish(st, st.Schedule.ToIntArray2D(), maxSteps: 12));
                Assert.True(ScheduleUtil.ContentDeepEquals(full.NewSchedule, delta.NewSchedule), $"{f} {m}");
                Assert.Equal(full.Report?.Breakdown, delta.Report?.Breakdown);
                Assert.Equal(NoMs(full.Logs), NoMs(delta.Logs));
            }
        });
    }
}
