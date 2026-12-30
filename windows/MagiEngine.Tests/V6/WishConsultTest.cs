using MagiEngine.Model;
using MagiEngine.Tests.Fixtures;
using MagiEngine.Tests.TestSupport;
using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>希望を 1 件ずつ外して試す計算（Kotlin <c>WishConsultTest</c>）。CP-SAT は差し替えて確かめ、最後の 1 本だけ本物で解く。</summary>
[Collection("PolishGateGlobal")]
public class WishConsultTest
{
    /// <summary>A は 1 日 1 人まで。2 日目に 2 人とも A を希望している。</summary>
    private static MagiState State(Dictionary<string, int>? wishes = null)
    {
        var st = StateJsonSerializer.Parse(FixtureLoader.ReadRaw("golden_state.json"));
        return st with
        {
            StartDate = "2026-01-01", EndDate = "2026-01-04",
            Shifts = new[] { new Shift("休", "休", "", "", ShiftRole.Rest), new Shift("A", "A", "0", "1") },
            Groups = new[] { new Group("G", "G"), new Group("H", "H") }, StaffList = new[] { new Staff("s0", 0), new Staff("s1", 1) },
            Use2Patterns = true, GroupShift = new[] { new[] { 1, 1 }, new[] { 1, 1 } }, GroupShiftApt = Array.Empty<string[]>(),
            Schedule = new[] { new[] { 0, 1, 0, 0 }, new[] { 0, 1, 0, 0 } }, Wishes = wishes ?? new Dictionary<string, int> { ["0,1"] = 1, ["1,1"] = 1, ["0,3"] = 0 },
            StaffRange = new Dictionary<string, MagiEngine.Model.Range>(), NeedDay1 = new Dictionary<string, string>(), NeedDay2 = new Dictionary<string, string>(),
            Cons1 = Array.Empty<C1Row>(), Cons2 = Array.Empty<C2Row>(), Cons3 = Array.Empty<C3Row>(), Cons3n = Array.Empty<C3Row>(),
            Cons3m = Array.Empty<C3Row>(), Cons3mn = Array.Empty<C3Row>(), Cons41 = Array.Empty<C41Row>(), Cons42 = Array.Empty<C42Row>(),
        };
    }

    private static int[][] BoardOf(MagiState st) => st.Schedule.Select(r => r.ToArray()).ToArray();

    /// <summary>希望の外れた 1 マスを休に変えてみる解き手。</summary>
    private static int[][] RestIfFree(MagiState st, Problem p, int[][] b, ViolationReport before, int lo, int hi)
    {
        var (best, rep) = (b, before);
        for (var i = 0; i < p.S; i++)
            for (var j = lo; j <= hi; j++)
            {
                if (p.WishLocked(i, j)) continue;
                var c = b.Copy2D();
                c[i][j] = 0;
                var r = UnifiedViolationChecker.Check(st, c);
                if (UnifiedViolationChecker.BetterReport(r, rep)) (best, rep) = (c, r);
            }
        return best;
    }

    [Fact]
    public void CellsAreTheFixedWishesOnRealData()
    {
        var st = StateJsonSerializer.Parse(FixtureLoader.ReadRaw("sept2026_state.json"));
        var p = new Problem(st);
        var cells = WishConsult.Cells(st);
        Assert.True(cells.Count > 50);
        foreach (var c in cells)
        {
            Assert.Equal(c.Shift, p.Wish[c.Staff][c.Day]);
            Assert.False(new Problem(WishConsult.Without(st, c)).WishFixed(c.Staff, c.Day));
        }
    }

    [Fact]
    public void ReleasingOneOfTwoOverCapWishesHelpsAndTheInputStays()
    {
        var st = State();
        var board = BoardOf(st);
        var seen = new List<int>();
        var o = WishConsult.Run(st, board, WishConsult.Cells(st), 2, RestIfFree, () => false, r => { lock (seen) seen.Add(r.Count); })!;
        Assert.False(o.Unsettled);
        Assert.Equal(new[] { 1, 2, 3 }, seen.OrderBy(x => x));
        double Drop(int i, int j) => o.Rows.Single(r => r.Cell.Staff == i && r.Cell.Day == j).Drop;
        Assert.True(Drop(0, 1) > 0.0);
        Assert.True(Drop(1, 1) > 0.0);
        Assert.Equal(0.0, Drop(0, 3), 9);   // 休の希望を外しても変わらない
        Assert.Equal(3, st.Wishes.Count);
        Assert.Equal(1, board[0][1]);
    }

    [Fact]
    public void ABoardThatStillImprovesIsNotCompared()
    {
        var st = State(new() { ["0,3"] = 0 });
        var o = WishConsult.Run(st, BoardOf(st), new[] { new WishConsult.Cell(0, 3, 0) }, 1, RestIfFree, () => false)!;
        Assert.True(o.Unsettled);
        Assert.Empty(o.Rows);
    }

    [Fact]
    public void ASolverThatFailsGivesNoAnswerAndAStopKeepsWhatWasDone()
    {
        var st = State();
        var b = BoardOf(st);
        var cells = WishConsult.Cells(st);
        Assert.Null(WishConsult.Run(st, b, cells, 2, (_, _, _, _, _, _) => null, () => false));
        var done = 0;
        var o = WishConsult.Run(st, b, cells, 1, RestIfFree, () => done >= 1, r => done = r.Count)!;
        Assert.Single(o.Rows);
    }

    /// <summary>採れない盤面（ほかの人の希望を崩す）は、良くなったことにしない。</summary>
    [Fact]
    public void ABoardThatBreaksAnotherWishIsIgnored()
    {
        var st = State();
        int[][] Breaks(MagiState s, Problem p, int[][] x, ViolationReport r, int lo, int hi) { var c = x.Copy2D(); c[0][1] = 0; c[1][1] = 0; return c; }
        var o = WishConsult.Run(st, BoardOf(st), new[] { new WishConsult.Cell(0, 1, 1) }, 1, Breaks, () => false)!;
        Assert.Equal(0.0, o.Rows.Single().Drop, 9);
    }

    /// <summary>本物の CP-SAT（C# だけ）: 小さい表で同じ答えになり、実データでは範囲の外の日を変えず、悪い盤面を返さない。</summary>
    [Fact]
    public void RealSolverAgreesAndStaysInsideTheDays()
    {
        using var on = new CpsatOn();
        var st = State();
        var o = WishConsult.Run(st, BoardOf(st), WishConsult.Cells(st), 2, WishConsult.Cpsat(() => false), () => false)!;
        Assert.False(o.Unsettled);
        Assert.All(o.Rows, r => Assert.Equal(r.Cell.Day == 1, r.Drop > 0.0));

        var real = StateJsonSerializer.Parse(FixtureLoader.ReadRaw("golden_state.json"));
        var p = new Problem(real);
        var b = p.WithManualPins(ScheduleUtil.NormalizeSchedule(BoardOf(real), p));
        var before = UnifiedViolationChecker.Check(real, b);
        var nb = WishConsult.Cpsat(() => false)(real, p, b, before, 5, 11)!;
        Assert.False(UnifiedViolationChecker.BetterReport(before, UnifiedViolationChecker.Check(real, nb)));
        for (var i = 0; i < p.S; i++)
            for (var j = 0; j < p.T; j++)
                if (j is < 5 or > 11) Assert.Equal(b[i][j], nb[i][j]);
    }
}
