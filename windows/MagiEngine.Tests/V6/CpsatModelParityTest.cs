using Google.OrTools.Sat;
using MagiEngine.Model;
using MagiEngine.Tests.Fixtures;
using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>
/// CP-SAT のモデルの採点がチェッカーと一致するか（Android の <c>tools/native/cpsat_bound_check.cpp</c> の写し）: 盤面を固定したモデルで、
/// 必須の件数と fair を除く重みは等しく、fair 込みの目的の最小は WeightedScore 以下（＝下限が常に正しい）。
/// </summary>
[Collection("PolishGateGlobal")]
public class CpsatModelParityTest : IDisposable
{
    public void Dispose() => ObjectiveWeights.Method = ObjectiveMethod.Weights;

    public static TheoryData<string, bool> Cases()
    {
        var d = new TheoryData<string, bool>();
        foreach (var f in CheckerSnapshotTest.Fixtures) { d.Add(f, false); d.Add(f, true); }
        return d;
    }

    /// <summary>書き換えに使う値＝モデルの定義域と同じ規則（空なら動かさない）。</summary>
    private static int[] DomainOf(Problem p, int[][] input, int i, int j)
    {
        var h = input[i][j];
        var real = h >= 0 && h < p.K;
        if (p.WishLocked(i, j)) return !p.Pinned(i, j) && real && h != p.Wish[i][j] ? new[] { p.Wish[i][j], h } : Array.Empty<int>();
        var dom = Enumerable.Range(0, p.K).Where(k => p.MayPlaceAt(i, j, k)).ToList();
        if (real && !dom.Contains(h)) dom.Add(h);
        return dom.ToArray();
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ModelScoresAnyBoardLikeTheChecker(string fixture, bool priority)
    {
        ObjectiveWeights.Method = priority ? ObjectiveMethod.Priority : ObjectiveMethod.Weights;
        CheckBoards(StateJsonSerializer.Parse(FixtureLoader.ReadRaw(fixture + ".json")));
    }

    /// <summary>同じシフトで始まる並びを足した規則でも一致する（できている並びの中は、別の並びの違反にも数えない＝Android 3.727.177）。</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void SameStartPatternsScoreLikeTheChecker(string fixture, bool priority)
    {
        ObjectiveWeights.Method = priority ? ObjectiveMethod.Priority : ObjectiveMethod.Weights;
        var st = StateJsonSerializer.Parse(FixtureLoader.ReadRaw(fixture + ".json"));
        var rest = st.Shifts[new Problem(st).RestIdx!.Value].Kigou;
        // 盤面に多い勤務 2 つから始まる並びにして、完成した窓が必ず出るようにする。
        var common = st.Schedule.SelectMany(r => r).Where(k => k >= 0 && st.Shifts[k].Kigou != rest).GroupBy(k => k)
            .OrderByDescending(g => g.Count()).Take(2).Select(g => st.Shifts[g.Key].Kigou);
        var extra = common.SelectMany(d => new[] { new C3Row(new[] { d, rest }), new C3Row(new[] { d, d, rest }), new C3Row(new[] { d, d, rest, rest }) }).ToList();
        CheckBoards(st with { Cons3 = st.Cons3.Concat(extra).ToList(), Cons3m = st.Cons3m.Concat(extra).ToList() });
    }

    private static void CheckBoards(MagiState st)
    {
        var p = new Problem(st);
        var input = ScheduleUtil.NormalizeSchedule(st.Schedule.Select(r => r.ToArray()).ToArray(), p);
        var fairW = ObjectiveWeights.Table().First(kv => kv.Key == "fair").Weight;
        var rng = new Random(7);
        var pinnedChecked = 0;
        for (var n = 0; n < 24; n++)
        {
            var b = input.Select(r => (int[])r.Clone()).ToArray();
            var q = n < 2 ? 0.0 : new[] { 0.02, 0.1, 0.3, 1.0 }[n / 2 % 4];
            // 偶数番目は全マスを定数にして組み、奇数番目は探索と同じ定義域で組んで盤面を制約で縛る。
            var pinned = n % 2 == 1;
            for (var i = 0; i < p.S; i++)
                for (var j = 0; j < p.T; j++)
                {
                    var dom = DomainOf(p, input, i, j);
                    if (dom.Length > 0 && rng.NextDouble() < q) b[i][j] = dom[rng.Next(dom.Length)];
                    if (!pinned) continue;
                    if (p.WishLocked(i, j)) { if (!dom.Contains(b[i][j])) b[i][j] = p.LockTo(i, j); }
                    else if (b[i][j] < 0) b[i][j] = dom.Length == 0 ? p.RestIdx ?? -1 : dom[rng.Next(dom.Length)];
                }
            var m = new CpsatModel(p).Build(CpsatSolver.Flatten(pinned ? input : b, p.T), new CpsatModel.Options { FixToHint = !pinned });
            if (pinned) { Assert.True(m.PinBoard(CpsatSolver.Flatten(b, p.T)), $"#{n}: 定義域の外"); pinnedChecked++; }
            m.Cp.Minimize(m.Objective);
            var r = CpRun.Solve(m.Cp.Proto, new CpRun.Params(30, 1, 1));
            Assert.Equal(CpSolverStatus.Optimal, r.Status);
            var rep = UnifiedViolationChecker.Check(st, b);
            Assert.True(rep.Hard == m.HardCount.Eval(r.Solution), $"#{n}: 必須 モデル {m.HardCount.Eval(r.Solution)}・チェッカー {rep.Hard}");
            var noFair = (long)(rep.WeightedScore - rep.Breakdown.GetValueOrDefault("fair") * fairW);
            Assert.True(noFair == m.Weighted.Eval(r.Solution), $"#{n}: 重み モデル {m.Weighted.Eval(r.Solution)}・チェッカー {noFair}");
            Assert.True(r.ObjectiveValue <= rep.WeightedScore + 0.5, $"#{n}: 下限 {r.ObjectiveValue} が実際 {rep.WeightedScore} を超えた");
            Assert.Equal(CpsatSolver.Flatten(b, p.T), m.BoardFrom(v => r.Solution[v]));
        }
        Assert.Equal(12, pinnedChecked);
    }
}
