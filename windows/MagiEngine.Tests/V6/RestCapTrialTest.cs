using MagiEngine.Model;
using MagiEngine.Tests.Fixtures;
using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>休の上限を 1 日ずつ上げて試す（Kotlin <c>RestCapTrialTest</c>）。CP-SAT は差し替えて、日の選び方と比べ方を確かめる。</summary>
public class RestCapTrialTest
{
    private static MagiState State(Dictionary<string, string> needDay2, bool use2 = true, Dictionary<string, string>? needDay1 = null, string restNeed2 = "")
    {
        var st = StateJsonSerializer.Parse(FixtureLoader.ReadRaw("golden_state.json"));
        return st with
        {
            Shifts = new[] { new Shift("休", "休", "", restNeed2, ShiftRole.Rest), new Shift("A", "A", "", "") },
            Groups = new[] { new Group("G", "G") }, StaffList = new[] { new Staff("s0", 0), new Staff("s1", 0) },
            Use2Patterns = use2, GroupShift = new[] { new[] { 1, 1 } }, GroupShiftApt = Array.Empty<string[]>(),
            Schedule = new[] { new[] { 0, 1, 1, 1 }, new[] { 1, 1, 1, 1 } }, Wishes = new Dictionary<string, int>(), StaffRange = new Dictionary<string, MagiEngine.Model.Range>(),
            NeedDay1 = needDay1 ?? new Dictionary<string, string>(), NeedDay2 = needDay2,
        };
    }

    private static readonly IReadOnlyDictionary<string, string> EmptyS = new Dictionary<string, string>();
    private static ViolationReport Report(double weighted, int hard = 0) =>
        new(EmptyS, EmptyS, EmptyS, new Dictionary<string, int>(), Total: 1, Hard: hard, Soft: 1, WeightedScore: weighted);
    private static RestCapTrial.Row Row(double drop, int hard = 0, int hardControl = 0) => new(0, 1, 2, hardControl, hard, drop);

    [Fact]
    public void DaysAreThoseWhoseRestCapIsZero()
    {
        Assert.Equal(new[] { 1, 3 }, RestCapTrial.Days(State(new() { ["0,1"] = "0", ["0,2"] = "1", ["0,3"] = "0", ["1,0"] = "0" })));
        Assert.Equal(new[] { 0, 1, 3 }, RestCapTrial.Days(State(new() { ["0,2"] = "2" }, restNeed2: "0")));
        Assert.Empty(RestCapTrial.Days(State(new() { ["0,1"] = "0" }, use2: false)));
        Assert.Empty(RestCapTrial.Days(State(new() { ["0,1"] = "0" }, needDay1: new() { ["0,1"] = "1" })));
    }

    [Fact]
    public void DaysMatchTheOptimizersZeroCapOnRealData()
    {
        var st = StateJsonSerializer.Parse(FixtureLoader.ReadRaw("sept2026_state.json"));
        var rest = ScheduleUtil.RestShiftIndex(st)!.Value;
        var p = new Problem(st);
        var days = RestCapTrial.Days(st);
        Assert.NotEmpty(days);
        Assert.Equal(Enumerable.Range(0, p.T).Where(j => p.CovOCell(rest, j, 1) > 0), days);
        foreach (var d in days) Assert.Equal(days.Where(x => x != d), RestCapTrial.Days(RestCapTrial.Raised(st, d)));
    }

    [Fact]
    public void TryDayComparesWithTheControlAndDoesNotTouchTheInput()
    {
        var st = State(new() { ["0,0"] = "0" });
        var board = st.Schedule.Select(r => r.ToArray()).ToArray();
        MagiState? seen = null;
        var r = RestCapTrial.TryDay(st, board, 0, Report(200.0), (s, _, b, _) =>
        {
            seen = s;
            var c = b.Copy2D();
            c[1][0] = 0;
            return new RestCapTrial.Solved(c, Report(150.0));
        })!;
        Assert.Equal("1", seen!.NeedDay2["0,0"]);
        Assert.Equal("0", st.NeedDay2["0,0"]);
        Assert.Equal(1, board[1][0]);
        Assert.Equal((1, 2), (r.RestBefore, r.RestAfter));
        Assert.Equal(25, r.DropPercent);
        Assert.True(r.Helps);
        Assert.Null(RestCapTrial.TryDay(st, board, 0, Report(200.0), (_, _, _, _) => null));
    }

    [Fact]
    public void HelpsNeedsAClearDropAndNoNewHard()
    {
        Assert.False(Row(0.06).Helps);
        Assert.True(Row(0.12).Helps);
        Assert.False(Row(0.40, hard: 1).Helps);
        Assert.True(Row(-0.20, hard: 0, hardControl: 1).Helps);
    }

    [Fact]
    public void BoardThatStillImprovesWithoutAnyChangeIsNotCompared()
    {
        Assert.True(RestCapTrial.Unsettled(Report(449_028.0), Report(254_673.0)));
        Assert.False(RestCapTrial.Unsettled(Report(69_813.0), Report(67_800.0)));
        Assert.True(RestCapTrial.Unsettled(Report(100.0, hard: 1), Report(100.0)));
        Assert.False(RestCapTrial.Unsettled(Report(0.0), Report(0.0)));
    }
}
