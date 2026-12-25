using MagiEngine.Model;
using MagiEngine.Tests.Fixtures;
using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>Kotlin <c>ForbiddenRunIndexTest</c> の移植: 索引版 <see cref="Problem.MakesForbiddenRun"/> とビット版 <see cref="C1DeltaPrefilter.StaffC3nFires"/> が、素朴な全走査と同じ答えを返すこと。</summary>
public class ForbiddenRunIndexTest
{
    private static bool NaiveMakes(Problem p, int[][] s, int i, int j, int k)
    {
        if (p.C3wBanned(i, j, k)) return true;
        foreach (var c in p.Cons3n)
        {
            int d = c.Seq.Length;
            if (d == 0 || d > p.T) continue;
            for (int st = Math.Max(0, j - d + 1); st <= Math.Min(j, p.T - d); st++)
                if (Enumerable.Range(0, d).All(l => (st + l == j ? k : s[i][st + l]) == c.Seq[l])) return true;
        }
        return false;
    }

    private static int NaiveFires(Problem p, int[] row)
    {
        int n = 0;
        foreach (var c in p.Cons3n)
        {
            int d = c.Seq.Length;
            if (d == 0 || d > p.T) continue;
            for (int st = 0; st <= p.T - d; st++) if (Enumerable.Range(0, d).All(l => row[st + l] == c.Seq[l])) n++;
        }
        return n;
    }

    [Fact]
    public void matchesNaiveScanOnRealData()
    {
        var files = new[] { "golden_state.json", "sample_state_v6.json", "blocked_covu_state.json", "sept2026_state.json", "oct2026_grid_state.json", "full_coverage_state.json" };
        for (int x = 0; x < files.Length; x++)
        {
            var st = StateJsonSerializer.Parse(FixtureLoader.ReadRaw(files[x]));
            var p = new Problem(st);
            var s = ScheduleUtil.NormalizeSchedule(st.Schedule.ToIntArray2D(), p);
            var rng = new JavaRandom(x + 1L);
            for (int n = 0; n < 400; n++)
            {
                int i = rng.NextInt(p.S);
                for (int c = 0; c < 6; c++) s[i][rng.NextInt(p.T)] = rng.NextInt(p.K);
                Assert.Equal(NaiveFires(p, s[i]), C1DeltaPrefilter.StaffC3nFires(p, s[i]));
                for (int j = 0; j < p.T; j++)
                {
                    int k = rng.NextInt(p.K);
                    Assert.True(NaiveMakes(p, s, i, j, k) == p.MakesForbiddenRun(s, i, j, k), $"{files[x]} i={i} j={j} k={k}");
                }
            }
        }
    }
}
