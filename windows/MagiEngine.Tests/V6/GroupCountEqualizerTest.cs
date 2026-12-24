using MagiEngine.Model;
using MagiEngine.Tests.TestSupport;
using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>グループ内の回数をそろえる（Kotlin <c>GroupCountEqualizerTest.kt</c>、Android 3.727.115）。</summary>
public class GroupCountEqualizerTest
{
    private const int K = 3;   // 0 休・1 D・2 A

    private static MagiState State(IReadOnlyList<IReadOnlyList<int>> sched, IReadOnlyDictionary<string, MagiEngine.Model.Range>? range = null, IReadOnlyDictionary<string, int>? wishes = null) =>
        MinimalState.Build(
            startDate: "2026-12-01", endDate: "2026-12-14",
            shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("D", "D", "", ""), new("A", "A", "", "") },
            groups: new List<Group> { new("G0", "G0"), new("G1", "G1") },
            staffList: Enumerable.Range(0, sched.Count).Select(i => new Staff($"s{i}", i < 3 ? 0 : 1)).ToList(),
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1 }, new List<int> { 1, 1, 1 } },
            schedule: sched, staffRange: range, wishes: wishes);

    private static List<Dictionary<int, int>> DayCounts(int[][] s, int t) =>
        Enumerable.Range(0, t).Select(j => s.GroupBy(r => r[j]).ToDictionary(g => g.Key, g => g.Count())).ToList();

    [Fact]
    public void equalizesWithinGroupAndKeepsEachDay()
    {
        var sched = new List<IReadOnlyList<int>>
        {
            Enumerable.Repeat(1, 14).ToList(), Enumerable.Range(0, 14).Select(j => j % 2 == 0 ? 1 : 0).ToList(),
            Enumerable.Repeat(0, 14).ToList(), Enumerable.Repeat(2, 14).ToList(),
        };
        var st = State(sched);
        var b = sched.Select(r => r.ToArray()).ToArray();
        var r = GroupCountEqualizer.Apply(st, b);
        Assert.True(r.Swaps > 0);
        Assert.True(r.SpreadAfter < r.SpreadBefore);
        Assert.Equal(DayCounts(b, 14), DayCounts(r.Schedule, 14));
        var d = Enumerable.Range(0, 3).Select(i => r.Schedule[i].Count(x => x == 1)).ToList();
        Assert.True(d.Max() - d.Min() <= 1);
        // 1 人だけのグループ（s3）は目標を持たないが、別のグループとの入れ替えの相手にはなる＝日ごとの人数だけ確かめる
    }

    /// <summary>1 組ずつでは進めない盤面（<see cref="monthWideChainWhenSingleSwapsAreBlocked"/> と同じ＝焼きなましだけが進める）。</summary>
    private static (MagiState St, int[][] B) BlockedBoard()
    {
        var sched = new List<IReadOnlyList<int>>
        {
            Enumerable.Range(0, 14).Select(j => j % 2 == 0 ? 1 : 0).ToList(),
            Enumerable.Range(0, 14).Select(j => j % 2 == 0 ? 0 : 2).ToList(),
            Enumerable.Repeat(2, 14).ToList(),
        };
        var range = new Dictionary<string, MagiEngine.Model.Range>
        {
            ["0,0"] = new("7", "7"), ["1,0"] = new("7", "7"), ["2,1"] = new("0", "0"), ["2,2"] = new("14", "14"),
        };
        return (State(sched, range), sched.Select(r => r.ToArray()).ToArray());
    }

    /// <summary>［ブースト］は既定の走りに長い走りを足す＝同じ種の既定よりそろいが悪くならない（構造の保証、Android 3.727.165）。必須・個人の範囲・日ごとの人数も守る。
    /// 既定の手数を小さくして（焼きなましが届かないことがある）、種を変えて確かめる。</summary>
    [Fact]
    public void boostNeverEndsWorseThanDefault()
    {
        var (st, b) = BlockedBoard();
        var hard0 = UnifiedViolationChecker.Check(st, b).Hard;
        var annealed = false; var better = 0;
        foreach (var iters in new[] { 30, 3_000 })
            for (var seed = 1L; seed <= 3L; seed++)
            {
                var plain = GroupCountEqualizer.Apply(st, b, new HashSet<int> { 1 }, annealIters: iters, seed: seed);
                var boosted = GroupCountEqualizer.Apply(st, b, new HashSet<int> { 1 }, annealIters: iters, seed: seed, boost: true);
                var tag = $"iters={iters} seed={seed}";
                Assert.True(boosted.SpreadAfter <= plain.SpreadAfter, $"{tag} {boosted.SpreadAfter} <= {plain.SpreadAfter}");
                Assert.True(boosted.SpreadAfter < boosted.SpreadBefore, tag);   // 長い走りは焼きなましでそろえる（1 組ずつでは 0 件の盤面）
                if (boosted.Swaps > 0) annealed = true;
                if (boosted.SpreadAfter < plain.SpreadAfter) better++;
                Assert.True(UnifiedViolationChecker.Check(st, boosted.Schedule).Hard <= hard0, tag);
                Assert.Equal(new[] { 7, 7 }, Enumerable.Range(0, 2).Select(i => boosted.Schedule[i].Count(x => x == 0)).ToArray());
                Assert.Equal(14, boosted.Schedule[2].Count(x => x == 2));
                Assert.Equal(DayCounts(b, 14), DayCounts(boosted.Schedule, 14));
                // boost ありは既定の結果を候補に含む＝既定と同じ盤面か、それより厳密にそろった盤面（同点で別の盤面へは替えない）
                Assert.True(boosted.SpreadAfter < plain.SpreadAfter || Same(boosted.Schedule, plain.Schedule), $"{tag} 既定と同じ盤面か厳密にそろう");
                // boost なしは種が同じなら何度でも同じ盤面（決定的）
                Assert.True(Same(plain.Schedule, GroupCountEqualizer.Apply(st, b, new HashSet<int> { 1 }, annealIters: iters, seed: seed).Schedule), tag);
            }
        Assert.True(annealed);
        Assert.True(better > 0, "長い走りを足しているなら、既定では届かない組のどれかで厳密によくなる");
    }

    private static bool Same(int[][] a, int[][] b) => a.Length == b.Length && a.Zip(b).All(x => x.First.SequenceEqual(x.Second));

    /// <summary>そろえる対象なし（選んだシフトに 2 人以上で比べる組が無い）は印 NoTarget で見分けられる（Android 3.727.165）。</summary>
    [Fact]
    public void noTargetIsFlagged()
    {
        var sched = new List<IReadOnlyList<int>>
        {
            Enumerable.Repeat(1, 14).ToList(), Enumerable.Range(0, 14).Select(j => j % 2 == 0 ? 1 : 0).ToList(),
            Enumerable.Repeat(0, 14).ToList(), Enumerable.Repeat(2, 14).ToList(),
        };
        var st = State(sched);
        var b = sched.Select(r => r.ToArray()).ToArray();
        var none = GroupCountEqualizer.Apply(st, b, new HashSet<int>());
        Assert.True(none.NoTarget);
        Assert.Equal(0, none.Swaps);
        Assert.True(Same(b, none.Schedule));
        Assert.False(GroupCountEqualizer.Apply(st, b).NoTarget);
        // 対象はあるが動かせない（1 組ずつでは進めず、焼きなましもしない）＝対象なしではない
        var (st2, b2) = BlockedBoard();
        var stuck = GroupCountEqualizer.Apply(st2, b2, new HashSet<int> { 1 }, annealIters: 0);
        Assert.Equal(0, stuck.Swaps);
        Assert.False(stuck.NoTarget);
    }

    /// <summary>ずれがすでに 0（全員同じ回数）なら探さない＝盤面は変わらない（ブーストでも）。</summary>
    [Fact]
    public void zeroSpreadLeavesTheBoardAlone()
    {
        // 12 日は 3 人で回し、残り 2 日は全員休＝3 人とも 休 6・D 4・A 4
        var sched = Enumerable.Range(0, 3).Select(i => (IReadOnlyList<int>)Enumerable.Range(0, 14).Select(j => j < 12 ? (j + i) % 3 : 0).ToList())
            .Append(Enumerable.Range(0, 14).Select(j => j < 12 ? 2 : 0).ToList()).ToList();
        var st = State(sched);
        var b = sched.Select(r => r.ToArray()).ToArray();
        foreach (var boost in new[] { false, true })
        {
            // 探さない＝焼きなましの走りに入らない: 停止の合図を見るのは 1 組ずつの段の 1 回だけ（走りに入れば走りごとに見る）
            var asked = 0;
            var r = GroupCountEqualizer.Apply(st, b, boost: boost, shouldStop: () => { asked++; return false; });
            Assert.True(asked <= 2, $"boost={boost} 停止の合図を見た回数 {asked}");
            Assert.Equal(0L, r.SpreadBefore); Assert.Equal(0L, r.SpreadAfter);
            Assert.Equal(0, r.Swaps);
            Assert.False(r.NoTarget);
            Assert.True(Same(b, r.Schedule));
        }
    }

    [Fact]
    public void onlyPickedShiftsAreTargeted()
    {
        var sched = new List<IReadOnlyList<int>>
        {
            Enumerable.Repeat(1, 14).ToList(), Enumerable.Repeat(0, 14).ToList(), Enumerable.Repeat(2, 14).ToList(), Enumerable.Repeat(0, 14).ToList(),
        };
        var st = State(sched);
        var b = sched.Select(r => r.ToArray()).ToArray();
        var onlyD = GroupCountEqualizer.Apply(st, b, new HashSet<int> { 1 });
        var onlyA = GroupCountEqualizer.Apply(st, b, new HashSet<int> { 2 });
        var d = Enumerable.Range(0, 3).Select(i => onlyD.Schedule[i].Count(x => x == 1)).ToList();
        Assert.True(d.Max() - d.Min() <= 1);
        var a = Enumerable.Range(0, 3).Select(i => onlyA.Schedule[i].Count(x => x == 2)).ToList();
        Assert.True(a.Max() - a.Min() <= 1);
        Assert.Equal(0, GroupCountEqualizer.Apply(st, b, new HashSet<int>()).Swaps);
    }

    /// <summary>そろえる対象に効いていない入れ替えは押す前へ戻す（<see cref="GroupCountEqualizer.DropIdleSwaps"/>、Android 3.727.167）。D だけをそろえる盤面で、
    /// 効いている入れ替え（0 日目の D）は残し、D に無関係な入れ替え（1 日目）と、1 つずつでは s3 の休の範囲（4 回固定）を外れるので
    /// 2 つまとめてしか戻せない入れ替え（2・3 日目）は戻す。</summary>
    [Fact]
    public void idleSwapsAreRevertedAndUsefulOnesKept()
    {
        var sched = new List<IReadOnlyList<int>>
        {
            new List<int> { 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0 },
            new List<int> { 0, 2, 0, 2, 0, 2, 0, 2, 0, 2, 0, 2, 0, 2 },
            new List<int> { 2, 0, 2, 0, 1, 1, 1, 1, 2, 0, 2, 0, 2, 0 },
            new List<int> { 2, 2, 0, 2, 2, 0, 2, 2, 0, 2, 2, 0, 2, 2 },
        };
        var p = new Problem(State(sched, new Dictionary<string, MagiEngine.Model.Range> { ["3,0"] = new("4", "4") }));
        var basis = sched.Select(r => r.ToArray()).ToArray();
        var bb = basis.Copy2D();
        bb[0][0] = 0; bb[1][0] = 1;   // 効いている: s0 の D を s1 へ
        bb[1][1] = 0; bb[2][1] = 2;   // 無関係: s1 の A と s2 の休
        bb[2][2] = 0; bb[3][2] = 2;   // s3 の休が 1 つ減る
        bb[2][3] = 2; bb[3][3] = 0;   // s3 の休が 1 つ戻る
        var elig = GroupCountEqualizer.Eligible(p, new HashSet<int> { 1 },
            Enumerable.Range(0, 4).Select(i => Enumerable.Range(0, K).Select(x => bb[i].Count(v => v == x)).ToArray()).ToArray());
        Assert.Equal(6, GroupCountEqualizer.DropIdleSwaps(p, basis, bb, elig));
        var want = basis.Copy2D(); want[0][0] = 0; want[1][0] = 1;
        Assert.True(Same(want, bb));
    }

    /// <summary>D だけをそろえると、D の動かない日は押す前のまま（範囲も必須も無い盤面＝D を含まない入れ替えはすべて戻せる）。
    /// ずれは小さくなり、日ごとの人数は不変、同じ種なら同じ盤面（決定的）。boost あり・なしの両方。</summary>
    [Fact]
    public void daysWithoutAPickedShiftMoveStayAsTheyWere()
    {
        var rng = new JavaRandom(7);   // 盤面を Kotlin のテストと同じにする
        var annealed = 0;
        for (var n = 0; n < 6; n++)
        {
            var sched = Enumerable.Range(0, 6).Select(_ => (IReadOnlyList<int>)Enumerable.Range(0, 14).Select(_ => rng.NextInt(K)).ToList()).ToList();
            var st = State(sched);
            var b = sched.Select(r => r.ToArray()).ToArray();
            foreach (var boost in new[] { false, true })
            {
                var greedy = GroupCountEqualizer.Apply(st, b, new HashSet<int> { 1 }, annealIters: 0);
                var r = GroupCountEqualizer.Apply(st, b, new HashSet<int> { 1 }, annealIters: 20_000, seed: n + 1L, boost: boost);
                var tag = $"盤面 {n} boost={boost}";
                Assert.True(r.SpreadAfter <= greedy.SpreadAfter, tag);
                if (r.SpreadAfter < greedy.SpreadAfter) annealed++;
                Assert.Equal(DayCounts(b, 14), DayCounts(r.Schedule, 14));
                for (var j = 0; j < 14; j++)
                {
                    var moved = Enumerable.Range(0, 6).Where(i => r.Schedule[i][j] != b[i][j]).ToList();
                    Assert.True(moved.Count == 0 || moved.Any(i => b[i][j] == 1 || r.Schedule[i][j] == 1), $"{tag} {j}日目: D の動かない入れ替えが残った");
                }
                Assert.Equal((Enumerable.Range(0, 6).Sum(i => Enumerable.Range(0, 14).Count(j => r.Schedule[i][j] != b[i][j])) + 1) / 2, r.Swaps);
                if (n == 0)   // 決定性は 1 盤面で足りる
                    Assert.True(Same(r.Schedule, GroupCountEqualizer.Apply(st, b, new HashSet<int> { 1 }, annealIters: 20_000, seed: n + 1L, boost: boost).Schedule), tag);
            }
        }
        Assert.True(annealed > 0, "焼きなましが効く盤面が 1 つも無い");
    }

    [Fact]
    public void crossGroupPartnerMovesCountsTheOwnGroupCannot()
    {
        // 休・D・A・B。G0＝s0・s1・s2、G1＝s3。毎日 s0=D・s1=A・s2=A・s3=B。s1・s2 は B を置けず（上限 0）、s0 は A を置けない＝
        // G0 の中ではどう入れ替えても D は s0 から動かない。G1 の s3 を介した入れ替えだけが D を渡せる（Android 3.727.122）。
        var sched = new List<IReadOnlyList<int>>
        {
            Enumerable.Repeat(1, 14).ToList(), Enumerable.Repeat(2, 14).ToList(), Enumerable.Repeat(2, 14).ToList(), Enumerable.Repeat(3, 14).ToList(),
        };
        var st = MinimalState.Build(
            startDate: "2026-12-01", endDate: "2026-12-14",
            shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("D", "D", "", ""), new("A", "A", "", ""), new("B", "B", "", "") },
            groups: new List<Group> { new("G0", "G0"), new("G1", "G1") },
            staffList: Enumerable.Range(0, 4).Select(i => new Staff($"s{i}", i < 3 ? 0 : 1)).ToList(),
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1, 1 }, new List<int> { 1, 1, 1, 1 } },
            schedule: sched,
            staffRange: new Dictionary<string, MagiEngine.Model.Range> { ["0,2"] = new("0", "0"), ["1,3"] = new("0", "0"), ["2,3"] = new("0", "0") });
        var b = sched.Select(r => r.ToArray()).ToArray();
        Assert.Equal(0, GroupCountEqualizer.Apply(st, b, new HashSet<int> { 1 }, annealIters: 0).Swaps);
        var r = GroupCountEqualizer.Apply(st, b, new HashSet<int> { 1 });
        var d = Enumerable.Range(0, 3).Select(i => r.Schedule[i].Count(x => x == 1)).ToList();
        Assert.True(d.Max() - d.Min() < 14, $"G0 の D が 1 人に偏らない: {string.Join(",", d)}");
        Assert.Equal(DayCounts(b, 14), DayCounts(r.Schedule, 14));
        for (var j = 0; j < 14; j++) Assert.True(r.Schedule[0][j] != 2 && r.Schedule[1][j] != 3 && r.Schedule[2][j] != 3);
    }

    [Fact]
    public void threePersonRotationWhenEveryPairSwapIsBlocked()
    {
        // 休・D・A・B の 4 種。上限 0 で s0 は B 不可・s1 は D 不可・s2 は A 不可。毎日 s0=D・s1=A・s2=B
        // → どの 2 人の入れ替えも誰かに置けないシフトが入る。3 人の回し（s0←A・s1←B・s2←D）だけが D を s0 から s2 へ渡せる。
        var sched = new List<IReadOnlyList<int>>
        {
            Enumerable.Repeat(1, 14).ToList(), Enumerable.Repeat(2, 14).ToList(), Enumerable.Repeat(3, 14).ToList(),
        };
        var st = MinimalState.Build(
            startDate: "2026-12-01", endDate: "2026-12-14",
            shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("D", "D", "", ""), new("A", "A", "", ""), new("B", "B", "", "") },
            groups: new List<Group> { new("G0", "G0") },
            staffList: Enumerable.Range(0, 3).Select(i => new Staff($"s{i}", 0)).ToList(),
            groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1, 1 } },
            schedule: sched,
            staffRange: new Dictionary<string, MagiEngine.Model.Range> { ["0,3"] = new("0", "0"), ["1,1"] = new("0", "0"), ["2,2"] = new("0", "0") });
        var b = sched.Select(r => r.ToArray()).ToArray();
        Assert.Equal(0, GroupCountEqualizer.Apply(st, b, new HashSet<int> { 1 }, annealIters: 0).Swaps);
        var r = GroupCountEqualizer.Apply(st, b, new HashSet<int> { 1 });
        var d = new[] { 0, 2 }.Select(i => r.Schedule[i].Count(x => x == 1)).ToList();
        Assert.True(Math.Abs(d[0] - d[1]) <= 1, $"D の差が 1 以内: {string.Join(",", d)}");
        for (var j = 0; j < 14; j++)
        {
            Assert.Equal(new HashSet<int> { 1, 2, 3 }, Enumerable.Range(0, 3).Select(i => r.Schedule[i][j]).ToHashSet());   // 日ごとの人数は不変
            Assert.True(r.Schedule[0][j] != 3 && r.Schedule[1][j] != 1 && r.Schedule[2][j] != 2);   // 置けないシフトは入らない
        }
    }

    [Fact]
    public void monthWideChainWhenSingleSwapsAreBlocked()
    {
        // 休は 2 人とも 7 回固定。偶数日の D↔休 は 1 組では休の範囲を外れ、奇数日の 休↔A は D が動かない
        // → 偶数日と奇数日の 2 組を合わせて初めて D がそろう（焼きなまし）。s2 は D 不可・A 14 回固定で動かない。
        var sched = new List<IReadOnlyList<int>>
        {
            Enumerable.Range(0, 14).Select(j => j % 2 == 0 ? 1 : 0).ToList(),
            Enumerable.Range(0, 14).Select(j => j % 2 == 0 ? 0 : 2).ToList(),
            Enumerable.Repeat(2, 14).ToList(),
        };
        var range = new Dictionary<string, MagiEngine.Model.Range>
        {
            ["0,0"] = new("7", "7"), ["1,0"] = new("7", "7"), ["2,1"] = new("0", "0"), ["2,2"] = new("14", "14"),
        };
        var st = State(sched, range);
        var b = sched.Select(r => r.ToArray()).ToArray();
        Assert.Equal(0, GroupCountEqualizer.Apply(st, b, new HashSet<int> { 1 }, annealIters: 0).Swaps);
        var r = GroupCountEqualizer.Apply(st, b, new HashSet<int> { 1 });
        var d = Enumerable.Range(0, 2).Select(i => r.Schedule[i].Count(x => x == 1)).ToList();
        Assert.True(Math.Abs(d[0] - d[1]) <= 1, $"D の差が 1 以内: {string.Join(",", d)}");
        Assert.Equal(new[] { 7, 7 }, Enumerable.Range(0, 2).Select(i => r.Schedule[i].Count(x => x == 0)).ToArray());
        Assert.Equal(DayCounts(b, 14), DayCounts(r.Schedule, 14));
    }

    [Fact]
    public void keepsWishesRangesAndNeverAddsHard()
    {
        var rng = new Random(11);
        for (var n = 0; n < 30; n++)
        {
            var sched = Enumerable.Range(0, 5).Select(_ => (IReadOnlyList<int>)Enumerable.Range(0, 14).Select(_ => rng.Next(K)).ToList()).ToList();
            var wishes = new Dictionary<string, int> { ["0,0"] = 1, ["1,3"] = 0 };
            var range = new Dictionary<string, MagiEngine.Model.Range> { ["1,1"] = new("2", "4") };
            var st = State(sched, range, wishes);
            var b = sched.Select(r => r.ToArray()).ToArray();
            var before = UnifiedViolationChecker.Check(st, b);
            var r = GroupCountEqualizer.Apply(st, b);
            var after = UnifiedViolationChecker.Check(st, r.Schedule);
            Assert.True(after.Hard <= before.Hard);
            Assert.True(r.SpreadAfter <= r.SpreadBefore);
            if (b[0][0] == 1) Assert.Equal(1, r.Schedule[0][0]);
            if (b[1][3] == 0) Assert.Equal(0, r.Schedule[1][3]);
            int Out(int[][] s) { var c = s[1].Count(x => x == 1); return Math.Max(0, 2 - c) + Math.Max(0, c - 4); }
            Assert.True(Out(r.Schedule) <= Out(b));
            Assert.Equal(DayCounts(b, 14), DayCounts(r.Schedule, 14));
        }
    }

    [Fact]
    public void lowersCheckerFairOnRealData()
    {
        // ずれは採点の fair と同じ物差し＝押したあとチェッカーの fair が増えない・必須が増えない（Android 3.727.125）
        foreach (var name in new[] { "golden_state.json", "oct2026_grid_state.json" })
        {
            var st = MagiEngine.Model.StateJsonSerializer.Parse(MagiEngine.Tests.Fixtures.FixtureLoader.ReadRaw(name));
            var b = ScheduleUtil.NormalizeSchedule(st.Schedule.Select(r => r.ToArray()).ToArray(), new Problem(st));
            var before = UnifiedViolationChecker.Check(st, b);
            var r = GroupCountEqualizer.Apply(st, b);
            var after = UnifiedViolationChecker.Check(st, r.Schedule);
            Assert.True(after.Breakdown.GetValueOrDefault("fair") <= before.Breakdown.GetValueOrDefault("fair"), name);
            Assert.True(after.Hard <= before.Hard, name);
        }
    }

    [Fact]
    public void countsStaffHoldingAShiftTheyCannotTakeNewly()
    {
        // fair の母集団は「置ける人、またはいま入っている人」（Android 3.727.133）。s0 は D の上限 0 なのに 6 回入っていて、置けるのは s1 だけ
        var sched = new List<IReadOnlyList<int>>
        {
            Enumerable.Range(0, 14).Select(j => j < 6 ? 1 : 0).ToList(),
            Enumerable.Repeat(0, 14).ToList(),
            Enumerable.Repeat(2, 14).ToList(),
            Enumerable.Repeat(0, 14).ToList(),
        };
        var range = new Dictionary<string, MagiEngine.Model.Range> { ["0,1"] = new("", "0"), ["2,1"] = new("", "0") };
        var st = State(sched, range);
        var b = sched.Select(r => r.ToArray()).ToArray();
        var before = UnifiedViolationChecker.Check(st, b);
        var res = GroupCountEqualizer.Apply(st, b, new HashSet<int> { 1 });
        var after = UnifiedViolationChecker.Check(st, res.Schedule);
        Assert.True(res.Swaps > 0);
        Assert.True(res.Schedule[0].Count(x => x == 1) < 6, "s0 の D が減る");
        Assert.True(after.Breakdown.GetValueOrDefault("fair") <= before.Breakdown.GetValueOrDefault("fair"));
        Assert.True(after.Hard <= before.Hard);
        Assert.Equal(DayCounts(b, 14), DayCounts(res.Schedule, 14));
    }

    [Fact]
    public void stopsWhenAsked()
    {
        var sched = new List<IReadOnlyList<int>>
        {
            Enumerable.Repeat(1, 14).ToList(),
            Enumerable.Range(0, 14).Select(j => j % 2 == 0 ? 1 : 0).ToList(),
            Enumerable.Repeat(0, 14).ToList(),
            Enumerable.Repeat(2, 14).ToList(),
        };
        var st = State(sched);
        var b = sched.Select(r => r.ToArray()).ToArray();
        var res = GroupCountEqualizer.Apply(st, b, shouldStop: () => true);
        Assert.Equal(0, res.Swaps);
        Assert.Equal(b.Select(r => r.ToList()), res.Schedule.Select(r => r.ToList()));
    }

    /// <summary>固定する回数が 1 件も無ければ組み直さず開始の盤面を返す（CP-SAT を呼ばない＝使えない環境でも null にならない）。</summary>
    [Fact]
    public void resolveWithNothingToFixReturnsTheStartBoard()
    {
        var st = State(new List<IReadOnlyList<int>> { Enumerable.Repeat(1, 14).ToList(), Enumerable.Range(0, 14).Select(j => j % 2 == 0 ? 1 : 0).ToList(), Enumerable.Repeat(0, 14).ToList(), Enumerable.Repeat(2, 14).ToList() });
        var b = st.Schedule.Select(r => r.ToArray()).ToArray();
        Assert.All(GroupCountEqualizer.FixedCounts(new Problem(st), b, new HashSet<int>()), v => Assert.True(v < 0));
        var r = GroupCountEqualizer.ResolveKeepingCounts(st, b, new HashSet<int>(), 1.0, 1);
        Assert.NotNull(r);
        Assert.Equal(b, r!.Board);
        Assert.Equal(0L, r.Accepted);
        Assert.False(r.Ran);
    }

    /// <summary>組み直しの採否の番兵: 個人の下限・上限からの外れ量が開始の盤面より増えた (職員,シフト) を数える。</summary>
    [Fact]
    public void rangeOutGrownCountsOnlyNewOrDeeperBreaches()
    {
        var sched = new List<IReadOnlyList<int>> { Enumerable.Range(0, 14).Select(j => j % 2 == 0 ? 1 : 0).ToList(), Enumerable.Repeat(0, 14).ToList(), Enumerable.Repeat(0, 14).ToList(), Enumerable.Repeat(2, 14).ToList() };
        var p = new Problem(State(sched, new Dictionary<string, MagiEngine.Model.Range> { ["0,0"] = new("7", "7"), ["0,1"] = new("", "6"), ["0,2"] = new("0", ""), ["1,0"] = new("10", "") }));
        var b = sched.Select(r => r.ToArray()).ToArray();
        static int[][] With(int[][] from, params (int I, int J, int V)[] set) { var c = from.Copy2D(); foreach (var (i, j, v) in set) c[i][j] = v; return c; }
        Assert.Equal(0, GroupCountEqualizer.RangeOutGrown(p, b, b));
        Assert.Equal(1, GroupCountEqualizer.RangeOutGrown(p, b, With(b, (0, 1, 2))));
        Assert.Equal(0, GroupCountEqualizer.RangeOutGrown(p, b, With(b, (0, 0, 2))));
        Assert.Equal(2, GroupCountEqualizer.RangeOutGrown(p, b, With(b, (0, 1, 1))));
        Assert.Equal(0, GroupCountEqualizer.RangeOutGrown(p, b, With(b, (1, 0, 1), (3, 0, 0), (3, 1, 1))));
        Assert.Equal(1, GroupCountEqualizer.RangeOutGrown(p, b, With(b, Enumerable.Range(0, 5).Select(j => (1, j, 1)).ToArray())));
        // 空きマスが 1 つある人: 組み直しはそのマスを必ず埋める＝上限の側は 1 回ぶん広げて見る
        var e = With(b, (0, 0, -1));
        Assert.Equal(0, GroupCountEqualizer.RangeOutGrown(p, e, With(e, (0, 0, 1))));
        Assert.Equal(0, GroupCountEqualizer.RangeOutGrown(p, e, With(e, (0, 0, 2))));
        Assert.Equal(2, GroupCountEqualizer.RangeOutGrown(p, e, With(e, (0, 0, 1), (0, 1, 1))));
    }

    /// <summary>空きマス（-1）のある人の回数は固定しない（CP-SAT はマスを必ず埋める＝固定すると解なし）。</summary>
    [Fact]
    public void staffWithBlankCellsAreNotFixed()
    {
        var full = new[] { Enumerable.Repeat(1, 14).ToList(), Enumerable.Range(0, 14).Select(j => j % 2 == 0 ? 1 : 0).ToList(), Enumerable.Repeat(0, 14).ToList(), Enumerable.Repeat(2, 14).ToList() };
        IReadOnlyList<IReadOnlyList<int>> Blank(params int[] who) => full.Select((r, i) => (IReadOnlyList<int>)(who.Contains(i) ? r.Take(13).Append(-1).ToList() : r)).ToList();
        var st = State(Blank(0, 1, 2));
        var eq = GroupCountEqualizer.Apply(st, st.Schedule.Select(r => r.ToArray()).ToArray());
        Assert.False(eq.NoTarget); Assert.True(eq.Swaps > 0);
        var r = GroupCountEqualizer.ResolveKeepingCounts(st, eq.Schedule, null, 1.0, 1)!;
        Assert.False(r.Ran);
        Assert.Equal(eq.Schedule, r.Board);
        var one = State(Blank(1));
        var p1 = new Problem(one); var b1 = one.Schedule.Select(x => x.ToArray()).ToArray();
        var fix = GroupCountEqualizer.FixedCounts(p1, b1, null);
        for (var x = 0; x < K; x++) { Assert.Equal(-1, fix[K + x]); Assert.True(fix[x] >= 0 && fix[2 * K + x] >= 0); }
        Assert.Equal(1, GroupCountEqualizer.UnfixedForEmpty(p1, b1, null));
    }
}
