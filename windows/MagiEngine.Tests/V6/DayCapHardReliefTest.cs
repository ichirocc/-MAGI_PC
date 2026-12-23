using MagiEngine.Model;
using MagiEngine.Tests.Fixtures;
using MagiEngine.Tests.TestSupport;
using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>上限 0 の日を守るせいで残る必須違反は、その日に置いて減らす（Kotlin <c>DayCapHardReliefTest</c> の 1 対 1 移植）。</summary>
public class DayCapHardReliefTest
{
    private static MagiState Load(string name) => StateJsonSerializer.Parse(FixtureLoader.ReadRaw(name));

    /// <summary>回数固定（下限＝上限）を外した版。見本は 10 人中 9 人の休が固定で、休を足す救済は回数固定を優先して止まる（Android 3.727.170）。</summary>
    private static MagiState LoadWithoutPins(string name)
    {
        var st = Load(name);
        return st with { StaffRange = st.StaffRange.Where(kv => kv.Value.Lo.Trim() != kv.Value.Hi.Trim()).ToDictionary(kv => kv.Key, kv => kv.Value) };
    }

    private static MagiState CapRest(MagiState st, int rest, int day)
    {
        var d1 = st.NeedDay1.ToDictionary(kv => kv.Key, kv => kv.Value);
        var d2 = st.NeedDay2.ToDictionary(kv => kv.Key, kv => kv.Value);
        d1[$"{rest},{day}"] = "0"; d2[$"{rest},{day}"] = "0";
        return st with { NeedDay1 = d1, NeedDay2 = d2 };
    }

    [Fact]
    public void PlacesOnACapZeroDayOnlyWhenTheHardCountDrops()
    {
        var st0 = LoadWithoutPins("sample_state_v6.json");
        var p0 = new Problem(st0);
        var rest = p0.RestIdx!.Value;
        var board = st0.Schedule.ToIntArray2D();
        var baseRep = UnifiedViolationChecker.Check(st0, board);
        var tried = 0;
        foreach (var cell in baseRep.Violations.Where(kv => kv.Value == "vio-c3n").Select(kv => kv.Key))
        {
            var ij = cell.Split(',').Select(int.Parse).ToArray();
            int i = ij[0], j = ij[1];
            if (p0.WishLocked(i, j) || p0.Pinned(i, j) || board[i][j] == rest || !p0.MayPlace(i, rest)) continue;
            var st = CapRest(st0, rest, j);
            var before = UnifiedViolationChecker.Check(st, board);
            var r = DayCapHardRelief.Apply(st, board, before, long.MaxValue);
            tried++;
            Assert.True(r.Report.Hard <= before.Hard, "必須が増えた");
            if (r.Placed.Count > 0)
            {
                Assert.True(r.Report.Hard < before.Hard, "置いたのに必須が減っていない");
                Assert.Equal(r.Report.Hard, UnifiedViolationChecker.Check(st, r.Schedule).Hard);
                return;
            }
        }
        Assert.Fail($"禁止の並びの候補が無い (tried={tried})");
    }

    /// <summary>救済で必須を減らした盤面を作り直しても、必須の多い結果へ置き換えない（入口で上限 0 の日のセルを外した基準だけと比べていた、Android 3.727.130 R1）。</summary>
    [Fact]
    public async Task RerunFromAReliefBoardNeverRaisesTheHardCount()
    {
        var st0 = LoadWithoutPins("sample_state_v6.json");
        var p0 = new Problem(st0);
        var rest = p0.RestIdx!.Value;
        var board = st0.Schedule.ToIntArray2D();
        var baseRep = UnifiedViolationChecker.Check(st0, board);
        foreach (var cell in baseRep.Violations.Where(kv => kv.Value == "vio-c3n").Select(kv => kv.Key))
        {
            var ij = cell.Split(',').Select(int.Parse).ToArray();
            int i = ij[0], j = ij[1];
            if (p0.WishLocked(i, j) || p0.Pinned(i, j) || board[i][j] == rest || !p0.MayPlace(i, rest)) continue;
            var st = CapRest(st0, rest, j);
            var r = DayCapHardRelief.Apply(st, board, UnifiedViolationChecker.Check(st, board), long.MaxValue);
            if (r.Placed.Count == 0) continue;
            var (cleared, n) = V6NativeOptimizer.ClearCappedCells(st, r.Schedule);
            Assert.True(n > 0);
            var clearedReport = UnifiedViolationChecker.Check(st, cleared);
            Assert.True(clearedReport.Hard > r.Report.Hard, "外した基準のほうが必須が多い前提");
            Assert.Equal(r.Report.Hard, V6NativeOptimizer.DayCapKeptBaseline(st, r.Schedule, clearedReport)!.Value.Report.Hard);
            var outRes = await V6FinalPort.HandleOptimize(st, secondsRaw: 1, schedule: r.Schedule.Copy2D(), workers: 1,
                requestedAlgorithm: V6Algorithm.V5, allowImpossible: true, seed: 7L);
            Assert.True(outRes.Report.Hard <= r.Report.Hard, $"必須 {r.Report.Hard} → {outRes.Report.Hard}");
            return;
        }
        Assert.Fail("救済の起きる盤面が無い");
    }

    /// <summary>入力以外の段が上限 0 の日に置いて必須を減らしていたら、そのセルを残した版も候補に足す（Android 3.727.131、sept2026）。入力は足さない。</summary>
    [Fact]
    public void DayCapKeptStagesAddsTheKeptBoardOnlyWhenItHasFewerHard()
    {
        var st0 = LoadWithoutPins("sample_state_v6.json");
        var p0 = new Problem(st0);
        var rest = p0.RestIdx!.Value;
        var board = st0.Schedule.ToIntArray2D();
        var baseRep = UnifiedViolationChecker.Check(st0, board);
        foreach (var cell in baseRep.Violations.Where(kv => kv.Value == "vio-c3n").Select(kv => kv.Key))
        {
            var ij = cell.Split(',').Select(int.Parse).ToArray();
            int i = ij[0], j = ij[1];
            if (p0.WishLocked(i, j) || p0.Pinned(i, j) || board[i][j] == rest || !p0.MayPlace(i, rest)) continue;
            var st = CapRest(st0, rest, j);
            var p = new Problem(st);
            var r = DayCapHardRelief.Apply(st, board, UnifiedViolationChecker.Check(st, board), long.MaxValue);
            if (r.Placed.Count == 0) continue;
            var stages = new List<V6FinalPort.StageCandidate>
            {
                new("入力", r.Schedule, r.Report),
                new("探索", board, UnifiedViolationChecker.Check(st, board)),
                new("後処理", r.Schedule, r.Report),
            };
            var added = V6FinalPort.DayCapKeptStages(st, p, stages, false);
            Assert.DoesNotContain(added, a => a.Label.StartsWith("入力"));
            var kept = Assert.Single(added, a => a.Label == "後処理（上限0の日を保つ）");
            Assert.Equal(r.Report.Hard, kept.Report.Hard);
            var cleared = V6FinalPort.ClearedCapZeroStages(st, p, stages, false);
            foreach (var a in added)
            {
                var c = Assert.Single(cleared, x => x.Label == a.Label.Replace("上限0の日を保つ", "上限0を外す"));
                Assert.True(a.Report.Hard < c.Report.Hard, $"{a.Label}: 外した版より必須が少ないときだけ足す");
            }
            return;
        }
        Assert.Fail("救済の起きる盤面が無い");
    }

    /// <summary>救済の 1 行（<see cref="DayCapHardRelief.LogLine"/>）: 新しく置いたセル・置かずに減った回・前から在るセル・最少と言えない断り。必須が減らなければ出さない。</summary>
    [Fact]
    public void TheLogLineTellsWhatWasPlacedAndWhatWasThereBefore()
    {
        var st0 = Load("sample_state_v6.json");
        var p0 = new Problem(st0);
        var rest = p0.RestIdx!.Value;
        var board = st0.Schedule.ToIntArray2D();
        bool Free(int s, int d) => !p0.WishLocked(s, d) && !p0.Pinned(s, d) && board[s][d] != rest;
        // 同じ日に、休でない自由なマスが 2 つ以上ある日を 1 日えらぶ
        var j = Enumerable.Range(0, p0.T).First(d => Enumerable.Range(0, p0.S).Count(s => Free(s, d)) >= 2);
        var two = Enumerable.Range(0, p0.S).Where(s => Free(s, j)).Take(2).ToArray();
        int i = two[0], i2 = two[1];
        var st = CapRest(st0, rest, j); var p = new Problem(st);
        int Rests(int[][] b) => Enumerable.Range(0, p.S).Count(s => b[s][j] == rest && p.Wish[s][j] != rest && p.Pin[s][j] != rest);
        int[][] With(int[][] b, int who, int k) { var c = b.Copy2D(); c[who][j] = k; return c; }
        var there = Rests(board) > 0 ? $"・前から上限 0 の日に在るセル {Rests(board)}" : "";
        var cell = $"{st.StaffList[i].Name} {V6PortAnalyzer.DayLabel(st.StartDate, j)}={st.Shifts[rest].Kigou}";
        var placed = With(board, i, rest);
        Assert.Equal($"必須違反を避けるため、上限 0 の日に置いた: {cell}（必須 3→2・変えたセル 1{there}。上限 0 の日の人員過剰として数える）", DayCapHardRelief.LogLine(st, board, 3, placed, 2));
        Assert.EndsWith("。置いた数は最少とは限らない）", DayCapHardRelief.LogLine(st, board, 3, placed, 2, leastPlaced: false));
        Assert.EndsWith("。必須も置いた数も最少とは限らない）", DayCapHardRelief.LogLine(st, board, 3, placed, 2, leastPlaced: false, leastHard: false));
        Assert.EndsWith("。必須は最少とは限らない）", DayCapHardRelief.LogLine(st, board, 3, placed, 2, leastHard: false));
        // 前の回に置いたセルが残る盤面から、置かずに減った回: 「置いていない」と言い切らず、在る数を添える
        var other = p.AllowedShiftsForStaff(i2).First(k => k != rest && k != board[i2][j]);
        Assert.Equal($"必須違反を減らした。上限 0 の日に新しく置いたセルは無い（必須 3→2・変えたセル 1・前から上限 0 の日に在るセル {Rests(board) + 1}）",
            DayCapHardRelief.LogLine(st, placed, 3, With(placed, i2, other), 2));
        Assert.Null(DayCapHardRelief.LogLine(st, board, 3, placed, 3));
    }

    /// <summary>置けるシフトがどれも上限 0 の日（逃げ先が無い）のマスへ置いた分も、置いたと書く。</summary>
    [Fact]
    public void ACellWithNoWayOutIsStillLoggedAsPlaced()
    {
        var st0 = Load("sample_state_v6.json");
        var board = st0.Schedule.ToIntArray2D();
        const int j = 0;
        var d1 = st0.NeedDay1.ToDictionary(kv => kv.Key, kv => kv.Value);
        var d2 = st0.NeedDay2.ToDictionary(kv => kv.Key, kv => kv.Value);
        for (var x = 0; x < new Problem(st0).K; x++) { d1[$"{x},{j}"] = "0"; d2[$"{x},{j}"] = "0"; }
        var st = st0 with { NeedDay1 = d1, NeedDay2 = d2 };
        var p = new Problem(st);
        var i = Enumerable.Range(0, p.S).First(s => !p.WishLocked(s, j) && !p.Pinned(s, j));
        var k = p.AllowedShiftsForStaff(i).First(x => x != board[i][j]);
        Assert.False(p.DayCapBanned(i, j, k), "前提: 逃げ先が無い");
        var after = board.Copy2D(); after[i][j] = k;
        Assert.StartsWith("必須違反を避けるため、上限 0 の日に置いた: ", DayCapHardRelief.LogLine(st, board, 3, after, 2));
    }

    /// <summary>A の 2 日だけが自由（ほかは希望で固定）。夜の次の日は休しか置けないのに、2 日の休は上限 0。rest＝A の休の回数の下限・上限（いまは 2 回）。</summary>
    private static MagiState NightThenCap(MagiEngine.Model.Range? rest) => MinimalState.Build(
        startDate: "2026-12-01", endDate: "2026-12-05",
        shifts: new List<Shift> { new("休", "休", "", "", ShiftRole.Rest), new("日", "日", "", ""), new("夜", "夜", "", "") },
        groups: new List<Group> { new("G0", "G0") }, staffList: new List<Staff> { new("A", 0), new("B", 0) },
        groupShift: new List<IReadOnlyList<int>> { new List<int> { 1, 1, 1 } },
        schedule: new List<IReadOnlyList<int>> { new List<int> { 2, 1, 0, 1, 0 }, new List<int> { 1, 1, 0, 1, 0 } },
        wishes: new Dictionary<string, int> { ["0,0"] = 2, ["0,2"] = 0, ["0,3"] = 1, ["0,4"] = 0, ["1,0"] = 1, ["1,1"] = 1, ["1,2"] = 0, ["1,3"] = 1, ["1,4"] = 0 },
        staffRange: rest is null ? null : new Dictionary<string, MagiEngine.Model.Range> { ["0,0"] = rest },
        needDay1: new Dictionary<string, string> { ["0,1"] = "0" },
        cons3n: new List<C3Row> { new(new List<string> { "夜", "日" }), new(new List<string> { "夜", "夜" }) });

    /// <summary>回数固定は必須より優先する（Android 3.727.170）: 固定が崩れる手は採らず、止めた固定と「何回にできれば減るか」を返す。ゆるめれば採る。</summary>
    [Fact]
    public void AFixedCountWinsOverTheHardViolation()
    {
        static DayCapHardRelief.Result Run(MagiEngine.Model.Range? rest)
        {
            var st = NightThenCap(rest); var b = st.Schedule.ToIntArray2D();
            return DayCapHardRelief.Apply(st, b, UnifiedViolationChecker.Check(st, b), long.MaxValue);
        }
        var held = Run(new("2", "2"));
        Assert.Equal(1, held.Report.Hard);
        Assert.Empty(held.Placed);
        Assert.Equal(NightThenCap(null).Schedule.ToIntArray2D(), held.Schedule);
        var h = held.PinHold!;
        Assert.Equal((0, "A 12/2(水)=休"), (h.HardIf, h.Place));
        Assert.Equal(new[] { new DayCapHardRelief.PinNeed(0, 0, "Aさんの休", 2, 3) }, h.Pins);
        Assert.Equal("回数固定（下限＝上限）を優先して置かなかった: A 12/2(水)=休 なら必須 1→0 だが、Aさんの休が 3回（固定 2回）になる。必須を減らすなら、この固定をゆるめる",
            DayCapHardRelief.PinHoldLine(1, h));
        Assert.Equal(new[] { (0, 0, 1) }, held.PinBlocks!.ByTarget());
        foreach (var loose in new MagiEngine.Model.Range?[] { null, new("2", "3"), new("3", "3") })
        {
            var r = Run(loose);
            Assert.Equal(0, r.Report.Hard);
            Assert.Equal(new[] { (0, 1, 0) }, r.Placed);
            Assert.Null(r.PinHold);
            Assert.Null(r.PinBlocks);
        }
    }

    /// <summary>最適化の全体でも: 必須が残り、終わり方・ログ・固定の影響の札が同じ固定を指す。固定が無ければ上限 0 の日に置いて 0 件。</summary>
    [Fact]
    public async Task TheWholeRunKeepsTheFixedCountAndSaysWhy()
    {
        static Task<V6FinalPort.ActionResult> Run(MagiEngine.Model.Range? rest)
        {
            var st = NightThenCap(rest);
            return V6FinalPort.HandleOptimize(st, secondsRaw: 1, schedule: st.Schedule.ToIntArray2D(), workers: 1,
                requestedAlgorithm: V6Algorithm.V5, allowImpossible: true, seed: 7L);
        }
        var held = await Run(new("2", "2"));
        Assert.Equal(1, held.Report.Hard);
        Assert.Equal(2, held.Schedule[0].Count(k => k == 0));
        Assert.Equal(new[] { new DayCapHardRelief.PinNeed(0, 0, "Aさんの休", 2, 3) }, held.Stop!.PinHold!.Pins);
        Assert.Contains(held.PinBlocks!.ByTarget(), t => t is { Staff: 0, Shift: 0 });
        Assert.Equal(1, held.Logs.Count(l => l.Level == "W" && l.Tag == "上限0の日" && l.Message.StartsWith("回数固定（下限＝上限）を優先して置かなかった: A 12/2(水)=休", StringComparison.Ordinal)));
        var free = await Run(null);
        Assert.Equal(0, free.Report.Hard);
        Assert.Null(free.Stop!.PinHold);
    }

    /// <summary>実データの形: 全員の全シフトの回数を今の回数に固定すると、固定なしなら減る盤面でも動かさない。知らせた固定を知らせた回数にすれば、知らせた件数まで減る。</summary>
    [Fact]
    public void LooseningTheReportedPinsReallyReducesTheHardCount()
    {
        var st0 = Load("sample_state_v6.json");
        var p0 = new Problem(st0);
        var rest = p0.RestIdx!.Value;
        var board = st0.Schedule.ToIntArray2D();
        var held = 0;
        foreach (var cell in UnifiedViolationChecker.Check(st0, board).Violations.Where(kv => kv.Value == "vio-c3n").Select(kv => kv.Key))
        {
            var ij = cell.Split(',').Select(int.Parse).ToArray();
            int i = ij[0], j = ij[1];
            if (p0.WishLocked(i, j) || p0.Pinned(i, j) || board[i][j] == rest || !p0.MayPlace(i, rest)) continue;
            var pinned = new Dictionary<string, MagiEngine.Model.Range>();
            for (var s = 0; s < p0.S; s++)
                foreach (var k in p0.AllowedShiftsForStaff(s)) { var n = board[s].Count(x => x == k).ToString(); pinned[$"{s},{k}"] = new(n, n); }
            var st = CapRest(st0, rest, j) with { StaffRange = pinned };
            var before = UnifiedViolationChecker.Check(st, board);
            var r = DayCapHardRelief.Apply(st, board, before, long.MaxValue);
            Assert.Equal(board, r.Schedule);   // 回数を固定した人は動かない
            if (r.PinHold is not { } h) continue;
            Assert.True(h.HardIf < before.Hard);
            foreach (var n in h.Pins) pinned[$"{n.Staff},{n.Shift}"] = new(Math.Min(n.Fixed, n.Needed).ToString(), Math.Max(n.Fixed, n.Needed).ToString());
            var loose = st with { StaffRange = pinned.ToDictionary(kv => kv.Key, kv => kv.Value) };
            Assert.True(DayCapHardRelief.Apply(loose, board, UnifiedViolationChecker.Check(loose, board), long.MaxValue).Report.Hard <= h.HardIf);
            held++;
        }
        Assert.True(held > 0, "固定で止まる盤面が無い");
    }

    [Fact]
    public void LeavesTheBoardAloneWithoutCapZeroDays()
    {
        var st = Load("sample_state_v6.json");
        var board = st.Schedule.ToIntArray2D();
        var rep = UnifiedViolationChecker.Check(st, board);
        var r = DayCapHardRelief.Apply(st, board, rep, long.MaxValue);
        Assert.Empty(r.Placed);
        Assert.Equal(rep.Hard, r.Report.Hard);
    }
}
