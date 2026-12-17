using MagiEngine.Model;
using MagiEngine.Tests.TestSupport;
using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>全員がそろう日（allHands）: 期間ごとに、グループの全員が除くシフト以外に就く日を必要日数以上（Kotlin <c>AllHandsRuleTest.kt</c>、Android 3.727.156）。</summary>
public class AllHandsRuleTest
{
    private const int K = 4;   // 0 休・1 有・2 D・3 A

    private static AllHands Rule(string period, string days, int[]? banned = null)
    {
        var b = banned ?? new[] { 0, 1 };
        var w = FreeDayRule.Windows(period, "2026-12-01", 31)!;
        int n = int.Parse(days);
        return new AllHands(0, Enumerable.Range(0, K).Select(b.Contains).ToArray(), w.SelectMany(x => new[] { x[0], x[1], Math.Min(n, x[1] - x[0] + 1) }).ToArray());
    }

    [Fact]
    public void deficitCountsMissingAllInDaysAndMarksTheClosestDay()
    {
        // 3 人とも第3週（12/14〜12/20）は D。そこから 2 人目の 12/15 を休、3 人目の 12/15 を休・12/16 を有にする
        var a = Enumerable.Range(0, 3).Select(_ => Enumerable.Repeat(2, 31).ToArray()).ToArray();
        var m = new[] { 0, 1, 2 };
        Assert.Equal(0, AllHandsRule.Deficit(a, m, Rule("第3週", "7")));
        a[1][14] = 0; a[2][14] = 0; a[2][15] = 1;
        Assert.Equal(2, AllHandsRule.Deficit(a, m, Rule("第3週", "7")));   // そろう日は 5 日
        Assert.Equal(0, AllHandsRule.Deficit(a, m, Rule("第3週", "5")));
        a[2][13] = -1;                                                        // 空きは出勤でない
        Assert.Equal(1, AllHandsRule.Deficit(a, m, Rule("第3週", "5")));
        Assert.Equal(0, AllHandsRule.Deficit(a, Array.Empty<int>(), Rule("第3週", "7")));   // 職員のいないグループは数えない
        // 足りない窓では、出勤していない人がいちばん少ない日（同数なら早い日）の、出勤していない人だけに印
        for (int j = 13; j <= 19; j++) a[0][j] = 0;
        var marks = new List<(int, int)>();
        AllHandsRule.ViolatingCells(a, m, Rule("第3週", "1"), (i, j) => marks.Add((i, j)));
        Assert.Equal(new List<(int, int)> { (0, 16) }, marks);
    }

    [Fact]
    public void matchesBruteForceOnRandomBoards()
    {
        var rng = new Random(20261216);
        string[] periods = { "毎週", "第2週", "1-10, 12/20〜12/31", "15" };
        for (int n = 0; n < 2_000; n++)
        {
            int s = 1 + rng.Next(5);
            var m = Enumerable.Range(0, s).ToArray();
            var a = Enumerable.Range(0, s).Select(_ => Enumerable.Range(0, 31).Select(_ => rng.Next(5) == 0 ? rng.Next(K + 1) - 1 : 2 + rng.Next(2)).ToArray()).ToArray();
            var c = Rule(periods[rng.Next(4)], $"{1 + rng.Next(4)}", new[] { rng.Next(K) });
            int want = 0;
            var marks = new List<(int, int)>();
            var wantMarks = new List<(int, int)>();
            for (int t = 0; t < c.Wins.Length; t += 3)
            {
                var days = Enumerable.Range(c.Wins[t], c.Wins[t + 1] - c.Wins[t] + 1).ToList();
                List<int> Absent(int j) => m.Where(i => a[i][j] < 0 || c.Banned[a[i][j]]).ToList();
                int ok = days.Count(j => Absent(j).Count == 0);
                if (ok < c.Wins[t + 2])
                {
                    want += c.Wins[t + 2] - ok;
                    int best = days.Where(j => Absent(j).Count > 0).MinBy(j => Absent(j).Count);
                    foreach (var i in Absent(best)) wantMarks.Add((i, best));
                }
            }
            Assert.Equal(want, AllHandsRule.Deficit(a, m, c));
            AllHandsRule.ViolatingCells(a, m, c, (i, j) => marks.Add((i, j)));
            Assert.Equal(wantMarks, marks);
        }
    }

    private static MagiState RandomState(Random rng)
    {
        const int s = 6, t = 31;
        var schedule = Enumerable.Range(0, s).Select(_ => (IReadOnlyList<int>)Enumerable.Range(0, t).Select(_ => rng.Next(4) == 0 ? rng.Next(K + 1) - 1 : 2 + rng.Next(2)).ToList()).ToList();
        return MinimalState.Build(
            startDate: "2026-12-01", endDate: "2026-12-31",
            shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("有", "有", "", ""), new("D", "D", "1", "1"), new("A", "A", "1", "") },
            groups: new List<Group> { new("柳", "柳"), new("G1", "G1") },
            staffList: Enumerable.Range(0, s).Select(i => new Staff($"s{i}", i % 2)).ToList(),
            use2Patterns: true,
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1, 1 }, new List<int> { 1, 1, 1, 1 } },
            schedule: schedule)
            with
            {
                ConsAllHands = new List<AllHandsRow>
                {
                    new("柳", new[] { "有", "休" }, "第3週", "2"),
                    new("G1", new[] { "休" }, "毎週", "3"),
                    new("柳", new[] { "A" }, "1-10, 12/20〜12/31", "4"),
                },
            };
    }

    [Fact]
    public void checkerAndEvaluatorAgree()
    {
        var rng = new Random(20261216);
        bool saw = false;
        for (int n = 0; n < 300; n++)
        {
            var st = RandomState(rng);
            var p = new Problem(st);
            Assert.Equal(3, p.ConsAllHands.Count);
            var b = ScheduleUtil.NormalizeSchedule(st.Schedule.Select(r => r.ToArray()).ToArray(), p);
            var rep = UnifiedViolationChecker.Check(st, b);
            int manual = p.ConsAllHands.Sum(c => AllHandsRule.Deficit(b, p.GroupMembers[c.GroupIdx], c));
            Assert.Equal(manual, rep.Breakdown.GetValueOrDefault("allHands"));
            // 評価器の SOFT は、規則を外した盤面との差がちょうど 件数×重み
            var p0 = new Problem(st with { ConsAllHands = new List<AllHandsRow>() });
            Assert.Equal(manual * ObjectiveWeights.Of("allHands"), new Evaluator(p).FullEvalParts(b)[1] - new Evaluator(p0).FullEvalParts(b)[1]);
            if (manual > 0) saw = true;
        }
        Assert.True(saw);
    }

    [Fact]
    public void deltaMatchesFull()
    {
        var rng = new Random(12);
        for (int n = 0; n < 20; n++)
        {
            var p = new Problem(RandomState(rng));
            var ev = new Evaluator(p);
            var de = new DeltaEvaluator(p);
            de.Reset(RandomState(rng).Schedule.Select(r => r.Select(x => Math.Max(0, x)).ToArray()).ToArray());
            for (int m = 0; m < 3_000; m++)
            {
                int i = rng.Next(p.S), j = rng.Next(p.T);
                int old = de.At(i, j);
                de.Apply(i, j, rng.Next(K));
                Assert.Equal(ev.FullEval(de.Snapshot()), de.Score());
                if (rng.Next(2) == 0) { de.Apply(i, j, old); Assert.Equal(ev.FullEval(de.Snapshot()), de.Score()); }
            }
            var snap = de.Snapshot();
            Assert.Equal(p.ConsAllHands.Sum(c => AllHandsRule.Deficit(snap, p.GroupMembers[c.GroupIdx], c)), de.FamilyRaw()["allHands"]);
        }
    }

    [Fact]
    public void unreadableRowsAreReportedNotEvaluated()
    {
        var st = RandomState(new Random(1)) with
        {
            ConsAllHands = new List<AllHandsRow>
            {
                new("無い", new[] { "休" }, "毎週", "1"), new("柳", new[] { "無" }, "毎週", "1"),
                new("柳", new[] { "休" }, "来週", "1"), new("柳", new[] { "休" }, "毎週", "0"),
            },
        };
        var p = new Problem(st);
        Assert.Empty(p.ConsAllHands);
        Assert.Equal(4, p.UnresolvedRows.Count(r => r.Item1 == "全員がそろう日"));
    }

    [Fact]
    public void csvAndJsonRoundTripKeepRows()
    {
        var st = RandomState(new Random(5));
        var r = ConstraintsCsvIO.Parse(ConstraintsCsvIO.Build(st), st)!;
        Assert.Equal(st.ConsAllHands, r.State.ConsAllHands);
        Assert.Equal(0, r.Rejected);
        var back = StateJsonSerializer.Parse(StateJsonSerializer.Serialize(st, st.Schedule.Select(x => x.ToArray()).ToArray()));
        Assert.Equal(st.ConsAllHands, back.ConsAllHands);
    }

    [Fact]
    public void renamesAndRefCountsFollowRows()
    {
        var st = RandomState(new Random(6));
        Assert.Equal(2, Ws1Ops.ShiftRefCount(st, "休"));
        Assert.Equal(2, Ws1Ops.GroupRefCount(st, "柳"));
        Assert.NotEqual(StateFingerprint.Of(st), StateFingerprint.Of(st with { ConsAllHands = new List<AllHandsRow>() }));
    }
}
