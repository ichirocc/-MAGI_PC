using MagiEngine.Model;
using MagiEngine.Tests.Fixtures;
using MagiEngine.V6;

namespace MagiEngine.Tests.V6;

/// <summary>必要人数を 1 か所ずつ 1 人減らして試す（Kotlin <c>NeedTrialTest</c>）。CP-SAT は差し替えて、所の選び方と比べ方を確かめる。</summary>
public class NeedTrialTest
{
    /// <summary>s0 は 4 日続けて勤務＝「4 日に休 1 回」が 1 件。どの日の A も s0 の 1 人だけ。</summary>
    private static MagiState State(string need1 = "1", string need2 = "", Dictionary<string, int>? wishes = null, Dictionary<string, string>? needDay1 = null)
    {
        var st = StateJsonSerializer.Parse(FixtureLoader.ReadRaw("golden_state.json"));
        return st with
        {
            Shifts = new[] { new Shift("休", "休", "", "", ShiftRole.Rest), new Shift("A", "A", need1, need2) },
            Groups = new[] { new Group("G", "G") }, StaffList = new[] { new Staff("s0", 0), new Staff("s1", 0) },
            Use2Patterns = true, GroupShift = new[] { new[] { 1, 1 } }, GroupShiftApt = Array.Empty<string[]>(),
            Schedule = new[] { new[] { 1, 1, 1, 1 }, new[] { 0, 0, 0, 0 } }, Wishes = wishes ?? new Dictionary<string, int>(), StaffRange = new Dictionary<string, MagiEngine.Model.Range>(),
            NeedDay1 = needDay1 ?? new Dictionary<string, string>(), NeedDay2 = new Dictionary<string, string>(),
            Cons1 = new[] { new C1Row("4", "休", "1") }, Cons2 = Array.Empty<C2Row>(), Cons3 = Array.Empty<C3Row>(), Cons3n = Array.Empty<C3Row>(),
            Cons3m = Array.Empty<C3Row>(), Cons3mn = Array.Empty<C3Row>(), Cons41 = Array.Empty<C41Row>(), Cons42 = Array.Empty<C42Row>(),
        };
    }

    private static readonly IReadOnlyDictionary<string, string> EmptyS = new Dictionary<string, string>();
    private static ViolationReport Report(double weighted, int hard = 0) =>
        new(EmptyS, EmptyS, EmptyS, new Dictionary<string, int>(), Total: 1, Hard: hard, Soft: 1, WeightedScore: weighted);
    private static NeedTrial.Row Row(double drop, int hard = 0, int hardControl = 0) => new(new NeedTrial.Spot(0, 1), 1, 0, hardControl, hard, drop);
    private static int[][] BoardOf(MagiState st) => st.Schedule.Select(r => r.ToArray()).ToArray();
    private static int[] DaysOf(MagiState st) => NeedTrial.Candidates(st, BoardOf(st)).Select(s => s.Day).OrderBy(d => d).ToArray();

    [Fact]
    public void CandidatesAreFullyUsedNeedsWhereOneFewerHelps()
    {
        Assert.Equal(new[] { 0, 1, 2, 3 }, DaysOf(State()));
        Assert.All(NeedTrial.Candidates(State(), BoardOf(State())), s => Assert.Equal(1, s.Shift));
        Assert.Equal(new[] { 1, 2, 3 }, DaysOf(State(wishes: new() { ["0,0"] = 1 })));
        Assert.Equal(new[] { 0, 1, 3 }, DaysOf(State(needDay1: new() { ["1,2"] = "0" })));
        Assert.Empty(DaysOf(State(need1: "1", need2: "0")));
        Assert.Empty(DaysOf(State(need1: "2")));
    }

    [Fact]
    public void CandidatesOnRealDataAreAtMostOnePerDayAndReallyReachable()
    {
        var st = StateJsonSerializer.Parse(FixtureLoader.ReadRaw("golden_state.json"));
        var b = BoardOf(st);
        var spots = NeedTrial.Candidates(st, b);
        Assert.Equal(BoardOf(st), b);
        Assert.Equal(NeedTrial.MaxSpots, spots.Count);
        Assert.Equal(spots.Count, spots.Select(s => s.Day).Distinct().Count());
        var p = new Problem(st);
        foreach (var s in spots)
        {
            var low = NeedTrial.Lowered(st, s);
            var q = new Problem(low);
            Assert.Equal(p.Need1[s.Shift][s.Day] - 1, q.Need1[s.Shift][s.Day]);
            Assert.Equal(0, q.CovUCell(s.Shift, s.Day, b.Count(r => r[s.Day] == s.Shift) - 1));
            var before = UnifiedViolationChecker.Check(low, b);
            bool TryAll(int u, int[][] c) => p.Placeable[u].Any(k =>
            {
                c[u][s.Day] = k;
                var r = UnifiedViolationChecker.Check(low, c);
                return r.Hard <= before.Hard && r.WeightedScore < before.WeightedScore;
            });
            int[][] Give(int i, int u) { var c = b.Copy2D(); c[i][s.Day] = b[u][s.Day]; return c; }
            Assert.True(Enumerable.Range(0, p.S).Where(u => !p.WishLocked(u, s.Day)).Any(u => TryAll(u, b.Copy2D()) ||
                Enumerable.Range(0, p.S).Any(i => b[i][s.Day] == s.Shift && i != u && !p.WishLocked(i, s.Day) && p.MayPlaceAt(i, s.Day, b[u][s.Day]) && TryAll(u, Give(i, u)))), $"{s}");
        }
    }

    [Fact]
    public void TrySpotLowersOnlyThatNeedAndDoesNotTouchTheInput()
    {
        var st = State(need2: "1");
        var board = BoardOf(st);
        MagiState? seen = null;
        var r = NeedTrial.TrySpot(st, board, new NeedTrial.Spot(2, 1), Report(200.0), (s, _, b, _) =>
        {
            seen = s;
            var c = b.Copy2D();
            c[0][2] = 0;
            return new RestCapTrial.Solved(c, Report(150.0));
        })!;
        Assert.Equal(new Dictionary<string, string> { ["1,2"] = "0" }, seen!.NeedDay1);
        Assert.Empty(seen.NeedDay2);
        Assert.Empty(st.NeedDay1);
        Assert.Equal(1, board[0][2]);
        Assert.Equal((1, 0), (r.Before, r.After));
        Assert.Equal(25, r.DropPercent);
        Assert.True(r.Helps);
        Assert.Null(NeedTrial.TrySpot(st, board, new NeedTrial.Spot(2, 1), Report(200.0), (_, _, _, _) => null));
    }

    [Fact]
    public void HelpsNeedsAClearDropAndNoNewHard()
    {
        Assert.False(Row(0.06).Helps);
        Assert.True(Row(0.12).Helps);
        Assert.False(Row(0.40, hard: 1).Helps);
        Assert.True(Row(-0.20, hard: 0, hardControl: 1).Helps);
    }
}
