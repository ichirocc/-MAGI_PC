using MagiEngine.Model;
using MagiEngine.Tests.TestSupport;
using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>指定シフト以外の日（freeDay）: 期間ごとに、グループの各職員が指定シフト以外の日を必要日数以上（Kotlin <c>FreeDayRuleTest.kt</c>、Android 3.727.146）。</summary>
public class FreeDayRuleTest
{
    private static List<(int, int)>? Wins(string period) => FreeDayRule.Windows(period, "2026-12-01", 31)?.Select(w => (w[0], w[1])).ToList();

    [Fact]
    public void periodsAreMondayStartWeeksAndDayRanges()
    {
        // 2026-12-01 は火曜＝1 週目は 12/1〜12/6、3 週目は 12/14〜12/20
        Assert.Equal(new List<(int, int)> { (13, 19) }, Wins("第3週"));
        Assert.Equal(new List<(int, int)> { (0, 5), (6, 12), (13, 19), (20, 26), (27, 30) }, Wins("毎週"));
        Assert.Equal(new List<(int, int)> { (0, 2), (13, 19) }, Wins("14-20、12/1〜12/3"));
        Assert.Equal(new List<(int, int)> { (13, 19) }, Wins("第３週, 第3週"));
        Assert.Equal(new List<(int, int)> { (9, 9) }, Wins("10"));
        Assert.Null(Wins("第6週"));
        Assert.Null(Wins("第99999999999週"));
        Assert.Null(Wins("20-14"));
        Assert.Null(Wins("来週"));
        Assert.Null(Wins(""));
    }

    private const int K = 4;   // 0 休・1 有・2 D・3 A

    private static FreeDay Rule(string period, int n, int[]? banned = null)
    {
        var b = banned ?? new[] { 0, 1 };
        var w = FreeDayRule.Windows(period, "2026-12-01", 31)!;
        return new FreeDay(0, Enumerable.Range(0, K).Select(b.Contains).ToArray(), w.SelectMany(x => new[] { x[0], x[1], Math.Min(n, x[1] - x[0] + 1) }).ToArray());
    }

    [Fact]
    public void deficitCountsMissingDaysPerWindowAndClampsShortWeeks()
    {
        var row = new int[31];
        Assert.Equal(1, FreeDayRule.Deficit(row, Rule("第3週", 1)));
        row[15] = 3;
        Assert.Equal(0, FreeDayRule.Deficit(row, Rule("第3週", 1)));
        row[16] = -1;                                                           // 空きセルも指定以外
        Assert.Equal(0, FreeDayRule.Deficit(row, Rule("第3週", 2)));
        Assert.Equal(1, FreeDayRule.Deficit(row, Rule("第3週", 3)));
        // 毎週 5 日: 最終週は 4 日しか無い＝必要 4。週ごとの不足 5+5+(5-2)+5+4
        Assert.Equal(5 + 5 + 3 + 5 + 4, FreeDayRule.Deficit(row, Rule("毎週", 5)));
        var marks = new List<int>();
        FreeDayRule.ViolatingCells(row, Rule("第3週", 3), marks.Add);
        Assert.Equal(new List<int> { 13, 14, 17, 18, 19 }, marks);
    }

    private static MagiState RandomState(Random rng, bool blanks = true)
    {
        const int s = 6, t = 31;
        var schedule = Enumerable.Range(0, s).Select(_ => (IReadOnlyList<int>)Enumerable.Range(0, t).Select(_ => blanks ? rng.Next(K + 1) - 1 : rng.Next(K)).ToList()).ToList();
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
                ConsFreeDay = new List<FreeDayRow>
                {
                    new("柳", new[] { "有", "休", "D" }, "第3週", "2"),
                    new("G1", new[] { "休" }, "毎週", "5"),
                    new("柳", new[] { "A" }, "1-10, 12/20〜12/31", "6"),
                },
            };
    }

    [Fact]
    public void checkerEvaluatorAndTierAgree()
    {
        var rng = new Random(20261208);
        bool saw = false;
        for (int n = 0; n < 300; n++)
        {
            var st = RandomState(rng, blanks: false);
            var p = new Problem(st);
            Assert.Equal(3, p.ConsFreeDay.Count);
            var b = st.Schedule.Select(r => r.ToArray()).ToArray();
            var rep = UnifiedViolationChecker.Check(st, b);
            int manual = p.ConsFreeDay.Sum(c => Enumerable.Range(0, p.S).Sum(i => p.Sgrp[i] == c.GroupIdx ? FreeDayRule.Deficit(b[i], c) : 0));
            Assert.Equal(manual, rep.Breakdown.GetValueOrDefault("freeDay"));
            Assert.Equal(manual, TierObjective.T1PerStaff(p, b)["freeDay"].Sum());
            if (manual > 0) saw = true;
        }
        Assert.True(saw);
    }

    [Fact]
    public void deltaMatchesFull()
    {
        var rng = new Random(11);
        for (int n = 0; n < 20; n++)
        {
            var p = new Problem(RandomState(rng));
            var ev = new Evaluator(p);
            var de = new DeltaEvaluator(p);
            de.Reset(RandomState(rng, blanks: false).Schedule.Select(x => x.ToArray()).ToArray());
            for (int m = 0; m < 3_000; m++)
            {
                int i = rng.Next(p.S), j = rng.Next(p.T);
                int old = de.At(i, j);
                de.Apply(i, j, rng.Next(K));
                Assert.Equal(ev.FullEval(de.Snapshot()), de.Score());
                if (rng.Next(2) == 0) { de.Apply(i, j, old); Assert.Equal(ev.FullEval(de.Snapshot()), de.Score()); }
            }
        }
    }

    [Fact]
    public void unreadableRowsAreReportedNotEvaluated()
    {
        var st = RandomState(new Random(1)) with
        {
            ConsFreeDay = new List<FreeDayRow>
            {
                new("無い", new[] { "休" }, "毎週", "1"), new("柳", new[] { "無" }, "毎週", "1"),
                new("柳", new[] { "休" }, "来週", "1"), new("柳", new[] { "休" }, "毎週", "0"),
            },
        };
        var p = new Problem(st);
        Assert.Empty(p.ConsFreeDay);
        Assert.Equal(4, p.UnresolvedRows.Count(r => r.Item1 == "指定シフト以外の日"));
    }

    [Fact]
    public void csvAndJsonRoundTripKeepRows()
    {
        var st = RandomState(new Random(5), blanks: false);
        var r = ConstraintsCsvIO.Parse(ConstraintsCsvIO.Build(st), st)!;
        Assert.Equal(st.ConsFreeDay, r.State.ConsFreeDay);
        Assert.Equal(0, r.Rejected);
        var back = StateJsonSerializer.Parse(StateJsonSerializer.Serialize(st, st.Schedule.Select(x => x.ToArray()).ToArray()));
        Assert.Equal(st.ConsFreeDay, back.ConsFreeDay);
    }

    [Fact]
    public void renamesAndRefCountsFollowRows()
    {
        var st = RandomState(new Random(6), blanks: false);
        Assert.Equal(2, Ws1Ops.ShiftRefCount(st, "休"));
        Assert.Equal(2, Ws1Ops.GroupRefCount(st, "柳"));
        Assert.NotEqual(StateFingerprint.Of(st), StateFingerprint.Of(st with { ConsFreeDay = new List<FreeDayRow>() }));
    }
}
