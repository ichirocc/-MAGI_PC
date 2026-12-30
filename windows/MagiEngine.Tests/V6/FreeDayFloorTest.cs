using MagiEngine.Model;
using MagiEngine.Tests.Fixtures;
using MagiEngine.Tests.TestSupport;
using MagiEngine.V6;
using Kind = MagiEngine.V6.FreeDayFloor.Kind;
using Range = MagiEngine.Model.Range;

namespace MagiEngine.Tests.V6;

/// <summary>「指定シフト以外の日」の不足の最少と理由（Kotlin <c>FreeDayFloorTest</c>）。最後の 2 件は OR-Tools で解く（C# だけ）。</summary>
[Collection("PolishGateGlobal")]
public class FreeDayFloorTest
{
    /// <summary>s0 は 7 日とも A＝「毎週 2 日は A 以外」に 2 日足りない。</summary>
    private static MagiState State(string need = "", Dictionary<string, string>? needDay1 = null, Dictionary<string, int>? wishes = null, C3Row[]? cons3n = null, Dictionary<string, Range>? staffRange = null)
    {
        var st = StateJsonSerializer.Parse(FixtureLoader.ReadRaw("golden_state.json"));
        return st with
        {
            StartDate = "2026-01-05", EndDate = "2026-01-11",
            Shifts = new[] { new Shift("休", "休", "", "", ShiftRole.Rest), new Shift("A", "A", need, "") },
            Groups = new[] { new Group("G", "G") }, StaffList = new[] { new Staff("s0", 0), new Staff("s1", 0) },
            Use2Patterns = true, GroupShift = new[] { new[] { 1, 1 } }, GroupShiftApt = Array.Empty<string[]>(),
            Schedule = new[] { Enumerable.Repeat(1, 7).ToArray(), Enumerable.Repeat(0, 7).ToArray() },
            Wishes = wishes ?? new(), StaffRange = staffRange ?? new(), NeedDay1 = needDay1 ?? new(), NeedDay2 = new Dictionary<string, string>(),
            Cons1 = Array.Empty<C1Row>(), Cons2 = Array.Empty<C2Row>(), Cons3 = Array.Empty<C3Row>(), Cons3n = cons3n ?? Array.Empty<C3Row>(),
            Cons3m = Array.Empty<C3Row>(), Cons3mn = Array.Empty<C3Row>(), Cons41 = Array.Empty<C41Row>(), Cons42 = Array.Empty<C42Row>(),
            Cons3w = Array.Empty<C3wRow>(), ExtWishes = Array.Empty<ExtWish>(),
            ConsFreeDay = new[] { new FreeDayRow("G", new[] { "A" }, "毎週", "2") },
        };
    }

    private static int[][] BoardOf(MagiState st) => st.Schedule.Select(r => r.ToArray()).ToArray();

    [Fact]
    public void NowCountsMissingDays() => Assert.Equal(2, FreeDayFloor.Now(State(), BoardOf(State())));

    [Fact]
    public void WithoutRemovesOnlyItsOwnKindAndSkipsUnregistered()
    {
        foreach (var k in FreeDayFloor.Kinds) Assert.Null(FreeDayFloor.Without(State(), k));
        var st = State("1", new() { ["1,2"] = "0" }, new() { ["0,0"] = 1 }, new[] { new C3Row(new[] { "A", "休" }) }, new() { ["0,1"] = new Range("7", "7") });
        var need = FreeDayFloor.Without(st, Kind.Need)!;
        Assert.All(need.Shifts, s => Assert.Equal("", s.Need1 + s.Need2));
        Assert.Empty(need.NeedDay1);
        Assert.Same(st.Wishes, need.Wishes);
        Assert.Same(st.Cons3n, need.Cons3n);
        var wish = FreeDayFloor.Without(st, Kind.Wish)!;
        Assert.Empty(wish.Wishes);
        Assert.Same(st.Shifts, wish.Shifts);
        var forbidden = FreeDayFloor.Without(st, Kind.Forbidden)!;
        Assert.Empty(forbidden.Cons3n);
        Assert.Same(st.Wishes, forbidden.Wishes);
        Assert.Same(st, FreeDayFloor.Without(st, Kind.FixedCount));
        Assert.Null(FreeDayFloor.Without(State(staffRange: new() { ["0,1"] = new Range("6", "7") }), Kind.FixedCount));
        Assert.Null(FreeDayFloor.Without(State(staffRange: new() { ["0,1"] = new Range("", "") }), Kind.FixedCount));
    }

    /// <summary>理由の計算は、必須の件数を最初の答えの件数でそろえる（外した設定で数え直さない）。</summary>
    [Fact]
    public void CausesKeepTheHardCountOfTheFirstAnswer()
    {
        var calls = new List<(int, bool, double)>();
        FreeDayFloor.Solver solver = (_, _, cap, pin, sec) => { calls.Add((cap, pin, sec)); return new(new(1, 1), 3); };
        var st = State("1", staffRange: new() { ["0,1"] = new Range("7", "7") });
        var b = BoardOf(st);
        var bas = FreeDayFloor.Base(st, b, solver)!;
        Assert.Equal(new FreeDayFloor.Row(Kind.Need, new(1, 1)), FreeDayFloor.Cause(st, b, bas, Kind.Need, solver));
        FreeDayFloor.Cause(st, b, bas, Kind.FixedCount, solver);
        Assert.Null(FreeDayFloor.Cause(st, b, bas, Kind.Wish, solver));
        Assert.Equal(new[] { (-1, true, 30.0), (3, true, 5.0), (3, false, 5.0) }, calls);
        Assert.Equal(new FreeDayFloor.Row(Kind.Need, null), FreeDayFloor.Cause(st, b, bas, Kind.Need, (_, _, _, _, _) => null));
    }

    /// <summary>s0 の A を 7 回に固定すると 2 日残る。固定か希望を外したときだけ減る。</summary>
    [Fact]
    public void SolverFindsTheMinimumAndWhatDecidesIt()
    {
        using var on = new CpsatOn();
        var solver = FreeDayFloor.Cpsat(() => false);
        var pinned = State(staffRange: new() { ["0,1"] = new Range("7", "7") });
        var a = FreeDayFloor.Base(pinned, BoardOf(pinned), solver)!;
        Assert.Equal((new FreeDayFloor.Span(2, 2), 0), (a.Span, a.Hard));
        Assert.Equal(new FreeDayFloor.Span(0, 0), FreeDayFloor.Cause(pinned, BoardOf(pinned), a, Kind.FixedCount, solver)!.Span);
        var wished = State(wishes: Enumerable.Range(0, 6).ToDictionary(j => $"0,{j}", _ => 1));
        var w = FreeDayFloor.Base(wished, BoardOf(wished), solver)!;
        Assert.Equal(new FreeDayFloor.Span(1, 1), w.Span);
        Assert.Equal(new FreeDayFloor.Span(0, 0), FreeDayFloor.Cause(wished, BoardOf(wished), w, Kind.Wish, solver)!.Span);
    }

    [Fact]
    public void SolverStopsBeforeStarting()
    {
        using var on = new CpsatOn();
        Assert.Null(FreeDayFloor.Base(State(), BoardOf(State()), FreeDayFloor.Cpsat(() => true)));
    }
}
